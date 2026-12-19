# Golden vectors

Every format and rule in `spec/` has vectors here, positive and refusal, and every vector is checked by a law in
`bootstrap/Laws` (`dotnet run --project experimental/vNext/bootstrap/Laws`). P1, P2 and P3 check their own
implementations against these same files.

## Two kinds

**Byte vectors** (`<format>/<case>.hex` or `<case>.txt`, beside `<case>.expect`) hold one instance of a format:

- `.hex`: the exact bytes as pairs of hex digits separated by any whitespace; `#` starts a comment that runs to the end
  of the line. Comments annotate fields; they are not bytes.
- `.txt`: the exact bytes of a text format (a manifest, PIR text), LF line endings, nothing added.
- `.expect`: lines of `key: value`. Every file has `meaning:` (what the case shows) and `expect:` (`accept`, or
  `refuse <CODE>`). An accepted case may add derived values its law checks (`sha256:` of the exact bytes, decoded
  fields, a state hash); a refused case may add `at:` (the field the reader stops at).

Positive byte vectors are written by the writers in `bootstrap/Formats` from the models in
`bootstrap/Laws/Vectors.cs` (`dotnet run --project experimental/vNext/bootstrap/Laws -- --write-vectors`); their laws
check that the committed bytes equal the writer's, that the reader accepts them, and that reading then writing gives
the same bytes. Refusal vectors are made by hand from a positive one, one defect each, and their laws check that the
reader refuses with the stated code.

**Table vectors** (`<rule>/<case>.txt`) hold many cases of one rule, one per line: `op operands = result` or
`op operands = refuse CODE`, with `#` comments. The law for the file runs every line. The grammar of each table is given
at the top of the file.

## Signed vectors

The signed vectors use the public test keys in `release.md` and `input.md`. The root signs the certificate and
genesis lease. The publishing key signs manifests and build associations. The test node signs the prepare and both
reports. HTTP examples embed those same records. For randomized signatures the generator compares signing inputs and
verifies the saved signature before reusing it, preserving the record's hash and all references to it.
The refusal table names a fixture, field, replacement and code per law. `n` is the P-384 subgroup order,
`max` is 48 bytes of FF, and `short` and `long` change length by one byte. The `signed-by` rows sign the same
input with a different test key. The `byte` rows change one byte of the signed input, keeping the signature.
The `release/signatures` and `input/signed-files` laws verify the original files.
Run `node design/probes-p3/verify.mjs` from vNext to check these records independently with Node 26 and OpenSSL 3.5.

The [independent probes](../../design/probes-spec/README.md) compare decoded PKM and TickInput fields and
refusals and follow `input/slice-spin` through migration, tick, chain, state and present bytes.

## Index

Each file has a law of its name, `<part>/<file>`, unless its part says otherwise. This is the one list: a spec links to its part.

<!-- From here the runner writes this file: --write-vectors. Law vectors/index checks it. -->

### fixed

Of [arithmetic.md](../arithmetic.md): tables.

| Vector | Expect | Shows |
|---|---|---|
| `add.txt` | every line | fixed add, sub, neg, abs, min, max, clamp: `<op> <type> <raw operands...> = <raw result>` (spec/arithmetic.md §2). |
| `bits.txt` | every line | A word's bits (spec/arithmetic.md §3): `rotl\|rotr <type> <a> <n> = <result>`, `bswap\|popcount\|lzcnt\|tzcnt <type> <a> = <result>`, `clmul u64 <a> <b> = <result>`, made by the plain loop of its definition. |
| `convert.txt` | every line | Conversions (spec/arithmetic.md §2): `<op> <operand> = <result>`. |
| `div.txt` | every line | fixed div: `div <type> <raw a> <raw b> = <raw result>`; result = RNE(a·65536 / b), saturated (spec/arithmetic.md §2). |
| `int.txt` | every line | Integers (spec/arithmetic.md §3): `<op> <type> <a> [<b>] = <result>`; operations add sub mul, each plain (proved), .wrap or .sat; div rem (truncating); shl shr. |
| `mul.txt` | every line | fixed mul: `mul <type> <raw a> <raw b> = <raw result>` (spec/arithmetic.md §2). |
| `refuse.txt` | every line | Refusals (spec/arithmetic.md, "Refusals"): `<op> <type> <operands...> = refuse <CODE>`. |
| `stream.txt` | every line | PCG32 streams (spec/arithmetic.md §4). |

Laws beside one for each file: `fixed/rational-agrees`, `fixed/shortest-round-trips`.

### abi

Of [abi.md](../abi.md): tables.

| Vector | Expect | Shows |
|---|---|---|
| `host.txt` | every line | The HostTable v1 (spec/abi.md §5). |
| `locate.txt` | every line | Argument and result locations on entry to the callee (spec/abi.md §1, §2): locate &lt;signature> = &lt;argument locations...> ; &lt;result location> A register name, or [rsp+N] with the return address at [rsp]; '-' is no result. |
| `signatures.txt` | every line | Signature texts and hashes (spec/abi.md §4): `hash <text> = <SHA-256(tag("puck.sig.v1") ‖ text)>`, or `parse <text> = refuse ABI02` for a text outside the grammar. |

### boot

Of [abi.md](../abi.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `no-worlds` | accept | a node with no world to run |
| `recorded` | accept | a restarted node told to play a recording in the slice's seat |
| `recording` | accept | the slice's node told to keep what its seat does |
| `refuse-checkpoint-missing` | refuse ABI06 | the resumed slice's boot record without its checkpoints, its size agreeing |
| `refuse-family` | refuse ABI06 | a family of 65 bytes |
| `refuse-flags` | refuse ABI06 | a flag that is not defined |
| `refuse-older-alone` | refuse ABI06 | an older checkpoint with no newer one |
| `refuse-order` | refuse ABI06 | worlds out of order |
| `refuse-padding` | refuse ABI06 | a byte after the family's name |
| `refuse-reason` | refuse ABI06 | a reason outside 1 to 3 |
| `refuse-size` | refuse ABI06 | a size that its one world does not fill |
| `refuse-switch-order` | refuse ABI06 | switches out of order |
| `refuse-switch-size` | refuse ABI06 | a switch count the record does not hold |
| `refuse-switch-zero` | refuse ABI06 | a switch at tick 0 |
| `refuse-truncated` | refuse ABI06 | the slice's boot record cut inside its world |
| `refuse-twice` | refuse ABI06 | one world listed twice |
| `refuse-version` | refuse ABI06 | a boot record of version 1 |
| `resumed-older` | accept | the same with the checkpoint it continued, which the node resumes after when the first is damaged or refused |
| `resumed` | accept | a restarted node told to resume the slice after tick 300 from checkpoint/slice |
| `scheduled` | accept | a replay with two hot updates: the slice's recording, the constant edit at 301 and back at 450 |
| `slice` | accept | a fresh node told to run the slice with its seat on a device |
| `three-worlds` | accept | a node swapped in, whose run is export 3: two worlds of one family, then a zone |

### layout

Of [layout.md](../layout.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `enum` | accept | enums over u32, i16 and a set over u64: numbers sorted, a renamed and a retired value, one in a struct in an array, and a default no name has |
| `ports-world` | accept | plan/ports: seat, arrivals, departures and visitor, with next_seq initially 1 |
| `position` | accept | plan/ports: pos exports only the position pair, 16 bytes |
| `push-draw` | accept | the draw pass's push block by the gpu rule: at vec2&lt;f32> @0, size f32 @8, color vec4&lt;f32> @16 (std430), 32 bytes |
| `refuse-default-run` | refuse LAY12 | rich with its last default run moved to offset 0, out of order |
| `refuse-duplicate-key` | refuse LAY06 | two fields with the key 'a' |
| `refuse-enum-gpu` | refuse LAY04 | an enum in a push block, which holds its number instead |
| `refuse-enum-number` | refuse LAY15 | two values of an enum with the number 3 |
| `refuse-enum-order` | refuse LAY99 | an enum's values out of the order of their numbers |
| `refuse-enum-range` | refuse LAY15 | a number outside the enum's u8 |
| `refuse-fixed-gpu` | refuse LAY04 | a push block holding a fixed: GPU blocks hold i32, u32, f32 and f16 only |
| `refuse-float-state` | refuse LAY04 | a state block holding an f32: state holds no floats |
| `refuse-forward` | refuse LAY03 | vec2's element points at type 5, which is not earlier in the table |
| `refuse-handle` | refuse LAY13 | a handle naming a u32 field, not a pool |
| `refuse-key-chars` | refuse LAY11 | a key with a '-' in it |
| `refuse-kind` | refuse LAY99 | a type record of kind 15, which no type has |
| `refuse-magic` | refuse LAY02 | a descriptor whose magic says version 2 |
| `refuse-offset` | refuse LAY05 | vel recorded at offset 24, where the rules put it at 16 |
| `refuse-reused-key` | refuse LAY06 | a field whose key is also retired: keys are never reused |
| `refuse-size` | refuse LAY05 | a block size that disagrees with its fields |
| `refuse-stream-array` | refuse LAY14 | an array of streams, which would share one seed |
| `refuse-trailing` | refuse LAY99 | slice-shape with one byte after its end |
| `refuse-truncated` | refuse LAY01 | slice-shape cut short |
| `rich` | accept | a pool of 3 structs, a handle into it, a stream, an i16 array, a bool defaulting to true, a fixed defaulting to 0.5 renamed from 'velocity', and a retired key |
| `slice-shape-renamed` | accept | the shape block after 'position: vec2 = (0, 0) from pos': key position, was [pos] (form A's lineage) |
| `slice-shape-spin` | accept | the layout edit: shape with spin: fixed added, 40 bytes |
| `slice-shape` | accept | the slice's shape block: pos and vel, vec2&lt;fixed> each, 32 bytes; its SHA-256 is shape's layout hash |
| `slice-world` | accept | the slice's world block: the seat pad's Stick command at offset 0 (spec/layout.md §6) |
| `stick` | accept | std.input's Stick seat type: x, y snorm16 and buttons u16, 6 bytes |
| `wide` | accept | 128-bit integers: a u128 at 16 after a bool, an i128 defaulting to -1, a vec2&lt;i128>, and a pool of two u128, 16-aligned like them |

Laws beside one for each file: `layout/no-invalid-default`, `layout/stream-starts-zero`.

### restore

Of [layout.md](../layout.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `rich-bool` | refuse LAY10 | alive holds 2, which is not a bool |
| `rich-free-slot` | refuse LAY10 | free pool slot 1 holds a non-zero byte: free slots are zeroed |
| `rich-occupancy` | refuse LAY10 | occupancy bit 3 is set in a pool of 3 |
| `rich-padding` | refuse LAY10 | a padding byte after alive is not zero |
| `rich-stream` | refuse LAY10 | the stream's inc is even |
| `rich` | accept | the rich block with one live person (slot 0, generation 1, hp 100) and a seeded stream |
| `shape-min` | refuse LAY10 | pos.y holds fixed MIN, which is not a value |
| `shape` | accept | a shape block with pos.x = 0.25 and vel.x = -0.004, accepted |

Laws beside one for each file: `restore/live-pool-padding`.

### present

Of [layout.md](../layout.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `after-switch` | accept | the first slot after a switch that changed the schema: flags 0, so the frame draws the current half alone |
| `refuse-flags` | refuse LAY10 | flags with bit 1 set |
| `slice` | accept | a slot of the slice's 16-byte present block (shape.pos): publication 7, tick 2, the slice's present schema, previous half valid; latest would be (7 &lt;&lt; 2) \| slot |

### state

Of [layout.md](../layout.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `refuse-padding` | refuse LAY10 | a byte between the world block (6 bytes) and shape (at 64) set |
| `slice-genesis` | accept | the slice's arena at genesis (4096 zero bytes: no streams) and its state hash at tick 0 |
| `slice-tick1` | accept | the arena after tick 1 of the trace (full right): pos.x = vel.x = 262, the seat's command in the world block |
| `slice-tick300` | accept | the trace's arena before the switch, named by checkpoint/slice |

### image

Of [image.md](../image.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `answer-cell` | accept | answer with one data-cell import: slot 0 will hold a stub-owned 64-byte cell |
| `answer` | accept | a leaf export returning 42 (mov eax, 42; ret) |
| `caller` | accept | imports answer's export 0 into slot 0 and returns its result + 1000 (call [rip+slot]; add eax, [rip+const]) |
| `hello` | accept | slice step 1's image: export 0 is run(host, arena, boot), which calls host.log("hello, puck", 11) and returns 0 |
| `refuse-cell-names` | refuse PKM08 | caller's import made a data cell while it still names an interface |
| `refuse-const-rva` | refuse PKM04 | const placed two pages past text |
| `refuse-export-offset` | refuse PKM06 | export 0 at text offset 4, not 16-aligned |
| `refuse-extent` | refuse PKM12 | an image whose text would extend to 2^31 - 4096 |
| `refuse-import-extent` | refuse PKM12 | the binding slots alone exceed the image extent |
| `refuse-import-kind` | refuse PKM07 | caller's import of kind 4 |
| `refuse-magic` | refuse PKM02 | an image whose magic starts with Q |
| `refuse-ordinal` | refuse PKM05 | export 0 numbered 1 |
| `refuse-reserved` | refuse PKM10 | a reserved header byte set |
| `refuse-short-bad-magic` | refuse PKM02 | hello cut inside its header, its magic starting with Q: the magic is read first |
| `refuse-short-magic` | refuse PKM01 | hello cut before the version |
| `refuse-target` | refuse PKM03 | target 2, which no image has |
| `refuse-trailing` | refuse PKM11 | hello with four bytes after const |
| `refuse-truncated` | refuse PKM01 | hello cut inside its header |
| `refuse-unwind` | refuse PKM09 | hello claims two unwind rows where const holds one |

Laws beside one for each file: `image/bindings`, `image/refuse-platform-import`, `image/run-answer-caller`, `image/run-hello`.

### plan

Of [plan.md](../plan.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `node-linux` | accept | the node plan for Linux: os 2 and the os.linux image, nothing else differs |
| `node-win` | accept | a node plan for Windows: entry block sched, run ordinal 0, a data-cell slot, node pools |
| `ports` | accept | a zone with a sampled inbound port, an inbound and an outbound event port, and a sampled export |
| `refuse-block` | refuse PLN05 | shape's block at 60, not 64-aligned |
| `refuse-cycle` | refuse PLN06 | code entries 0 and 1 import each other |
| `refuse-kind` | refuse PLN03 | a world plan that names an OS |
| `refuse-magic` | refuse PLN02 | a plan whose magic is damaged |
| `refuse-op` | refuse PLN11 | a migration op writing past the new arena |
| `refuse-present` | refuse PLN08 | a present field reading past the arena |
| `refuse-rate` | refuse PLN04 | a rate of 11, which does not divide 50400 |
| `refuse-reserved` | refuse PLN99 | a plan with a reserved header byte set |
| `refuse-sampled` | refuse PLN16 | a sampled port with capacity 2: a sampled port holds one record |
| `refuse-schedule` | refuse PLN07 | a schedule listing 'left' twice and 'right' never |
| `refuse-slot` | refuse PLN06 | a slot naming code entry 9 of 4 |
| `refuse-trailing` | refuse PLN99 | the slice's plan with one byte after its budget section |
| `refuse-truncated` | refuse PLN01 | the slice's plan cut inside its sim section |
| `refuse-unsorted` | refuse PLN09 | ports out of key order |
| `slice-color` | accept | after the colour edit: only the frame program differs, so sim-plan equals the slice's and state hashes run on unchanged |
| `slice-constant` | accept | after the constant edit (accel 0.006): only shape's image differs; the arena digest is the slice's, so the switch carries state by identity |
| `slice-spin` | accept | after the field edit (spin: fixed added): a derived migration from the slice's arena digest copies the world block, pos and vel |
| `slice` | accept | the slice's world plan: one seat (pad: Stick), one instance (shape at 64, tick ordinal 0, reading the seat), one present field (pos), the frame program of frame/slice |
| `two-bindings` | accept | two instances of the caller image, bound to two different answer images: two code entries, two mapped bindings |

Laws beside one for each file: `plan/edits`, `plan/migrate-runs`, `plan/migration-from`, `plan/migration-read-bounds`, `plan/refuse-ambiguous-block`, `plan/refuse-duplicate-block`, `plan/refuse-export-range`, `plan/refuse-node-entry`, `plan/refuse-port-capacity`, `plan/refuse-port-range`, `plan/refuse-read-before-writer`, `plan/refuse-world-entry`, `plan/refuse-world-offset`, `plan/rename-history`, `plan/shrink-refuses`, `plan/unsigned-sections`.

### source

Of [plan.md](../plan.md): a table.

| Vector | Expect | Shows |
|---|---|---|
| `keys.txt` | every line | source_hash and build_key (spec/plan.md §1). |

### products

Of [plan.md](../plan.md): a table, and the laws of what the compiler makes.

| Vector | Expect | Shows |
|---|---|---|
| `names.txt` | every line | The names puckc gives its fixtures' products (spec/plan.md §1), the same on every OS and in every checkout. |

Laws beside one for each file: `products/added-field`, `products/budget`, `products/colour-edit`, `products/dispatch`, `products/elf-runs`, `products/executable`, `products/form-a-edits`, `products/host`, `products/image`, `products/import-aliases`, `products/imports`, `products/key-ignores-path`, `products/lineage`, `products/link-subsystem`, `products/link-windows`, `products/migrate-cache-layout`, `products/migrate-needs-predecessor`, `products/migrate-two-layouts`, `products/migrate-unused`, `products/migrate-widens`, `products/names-are-content`, `products/native-module`, `products/node-migrates`, `products/node-names-are-content`, `products/node-resumes`, `products/node-table`, `products/one-symbol-two-libraries`, `products/plan-node-linux`, `products/plan-node-win`, `products/plan-slice`, `products/plan-slice-color`, `products/plan-slice-constant`, `products/plan-slice-spin`, `products/rebuilds-one-module`, `products/shaders`, `products/shared-import`, `products/start-name`, `products/type-change`.

### frame

Of [frame.md](../frame.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `refuse-kind` | refuse FRM06 | a pass of kind 3 |
| `refuse-magic` | refuse FRM05 | a frame program of version 9 |
| `refuse-push-size` | refuse FRM03 | a push block of 136 bytes |
| `refuse-source` | refuse FRM07 | the colour source writing 5 floats from offset 16 of a 32-byte block |
| `refuse-trailing` | refuse FRM99 | the slice's frame program with one byte after its constants |
| `refuse-truncated` | refuse FRM04 | the slice's frame program cut inside its first pass |
| `slice-color` | accept | the colour edit: the constant bytes change, nothing else |
| `slice` | accept | the slice's draw pass: clear (0.05, 0.05, 0.08, 1) to the swapchain, 3 vertices, push at &lt;- shown(pos) interpolated, size 0.1 and color (1, 0.6, 0.1, 1) from the constant bytes |

Laws beside one for each file: `frame/color-write-after-write`.

### scanout

Of [frame.md](../frame.md): a recorded table: one device's present timing reports, and the first each swapchain's check must refuse.

| Vector | Expect | Shows |
|---|---|---|
| `turing-dwm.txt` | every line | IMAGE_FIRST_PIXEL_OUT reports as an RTX 2060 (Turing, driver 621.47) gave them for a window under DWM, recorded by gpu-win/present's first session at fd31ddd513 on 2026-12-18: Windows 11 Pro 10.0.26300, Dell S2722DGM at 2560x1440 on a 60 Hz desktop (165 Hz panel), NVIDIA's global profile with G-SYNC on for fullscreen and windowed; the surface said fixed. |

### calls

Of [frame.md](../frame.md): a recording: what the engine asks of Vulkan over a stand-in for the driver.

| Vector | Expect | Shows |
|---|---|---|
| `sessions.txt` | every line | What the engine asks of Vulkan in six sessions over a stand-in for the driver, call for call (src/gpu, src/node/frames.puck). |

### budget

Of [budget.md](../budget.md): laws alone: the budget section's bytes are in every plan vector.

Laws: `budget/need`, `budget/swap`.

### input

Of [input.md](../input.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `ports-rebound` | accept | changing the source resets its floor before delivery |
| `ports` | accept | every record kind against plan/ports: a route for arrivals, a command, a sample on visitor (sent at the player's tick 8), events 4 and 5 on arrivals, an acknowledgement of 3 on departures |
| `refuse-ack` | refuse INP09 | an acknowledgement of 3 when 3 is already acknowledged |
| `refuse-flags` | refuse INP02 | flags with bit 1 set |
| `refuse-length` | refuse INP04 | a 4-byte command for a 6-byte Stick |
| `refuse-pending` | refuse INP15 | departures still has three pending events |
| `refuse-port` | refuse INP06 | a sample on port 0 (arrivals), an event port |
| `refuse-sample-axis` | refuse INP14 | an invalid Stick arriving as a sampled record |
| `refuse-sample-length` | refuse INP07 | a 2-byte sample for a 6-byte record |
| `refuse-sender` | refuse INP16 | an event from another world |
| `refuse-seq` | refuse INP08 | events 4 and 5 when the port's floor is 4: seq 4 is a duplicate |
| `refuse-snorm` | refuse INP14 | x = -32768, which a quantizer never records (the axis is clamped to -32767) |
| `refuse-trailing` | refuse INP10 | slice-right with one byte after its acknowledgements |
| `refuse-truncated` | refuse INP01 | slice-right cut inside its counts |
| `refuse-unsorted` | refuse INP03 | events out of seq order |
| `refuse-zero` | refuse INP05 | an all-zero command, which must be omitted |
| `slice-buttons` | accept | tick 2: x = -32767, y = 16384, buttons = 1 |
| `slice-empty` | accept | tick 1 with nothing: no seat command (the stick is centred), no deliveries |
| `slice-right` | accept | tick 1 of the trace: seat 0 (pad) full right, x = 32767, y = 0, no buttons |
| `slice-spin` | accept | branch after slice-right: switch at tick 2 to the added spin field, then apply slice-buttons |
| `slice-switch` | accept | the trace's tick 301: the switch to plan/slice-constant by its full hash, then the stick |

Laws beside one for each file: `input/node-lease-high-s`, `input/prepare-high-s`, `input/report-high-s`, `input/root-lease-high-s`, `input/sequence-wrap`, `input/signatures`, `input/signed-files`.

### recording

Of [input.md](../input.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `refuse-gap` | refuse INP11 | tick 3 after tick 1 |
| `refuse-switch` | refuse INP21 | a sealed input where a seat's commands belong |
| `refuse-truncated` | refuse INP01 | a recording cut inside its last tick |
| `slice` | accept | three ticks of the slice's seat: full right, nothing, then a stick with a button |

### chain

Of [input.md](../input.md): bytes, and the golden trace.

| Vector | Expect | Shows |
|---|---|---|
| `first` | accept | first input after genesis at epoch 0 |
| `refuse-gap` | refuse INP11 | tick 2 immediately after genesis |
| `slice-trace.txt` | every line | The slice's golden trace (spec/input.md §3, spec/layout.md §9): world, genesis, then one line per tick: tick &lt;t> epoch &lt;e> plan &lt;plan hash> input &lt;TickInput hex> chain &lt;chain_t> state &lt;state_t> pos &lt;x> &lt;y> vel &lt;x> &lt;y> The stick is PirRunLaws.Stick; at tick 301 the input switches to plan/slice-constant (accel 0.006), whose arena digest is the slice's, so the state carries by identity. |

Laws beside one for each file: `chain/mismatched-tick`, `chain/plan-in-chain`.

### lease

Of [input.md](../input.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `genesis-body` | accept | the signing input of the slice's epoch-0 lease: held by the owner from tick 1; the owner's root signs these bytes (ecdsa-p384-sha384, law input/signatures) |
| `genesis` | accept | the genesis lease signed by the owner's root (P-384), named by transfer-body |
| `refuse-short` | refuse INP01 | truncated genesis signing input |
| `transfer-body` | accept | the signing input of the epoch-1 lease to the test node from tick 301, naming the checkpoint above; signed by the epoch-0 holder |

### checkpoint

Of [input.md](../input.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `refuse-short` | refuse INP01 | truncated checkpoint |
| `refuse-v1` | refuse INP01 | a whole checkpoint of the version before, whose state was a SHA-256 |
| `slice` | accept | the trace at tick 300, naming state/slice-tick300 |

### prepare

Of [input.md](../input.md): bytes.

| Vector | Expect | Shows |
|---|---|---|
| `ready-signed` | accept | the ready acknowledgement signed by the test node with P-384 |
| `ready` | accept | the test node's ready acknowledgement for slice → slice-constant (signing input) |
| `refuse-scheme` | refuse INP17 | a prepare naming a scheme v1 does not use |
| `refuse-signature-length` | refuse INP01 | truncated prepare record |
| `refuse-status` | refuse INP13 | status 3, which is neither ready nor refused |
| `refused` | accept | a refusal at prepare with its reason (signing input) |

### report

Of [input.md](../input.md): text.

| Vector | Expect | Shows |
|---|---|---|
| `accepted` | accept | the test node's signed report accepting slice-constant at tick 301 |
| `refuse-nonascii` | refuse INP12 | a byte outside the report alphabet |
| `refuse-order` | refuse INP12 | the epoch line moved after outcome |
| `refuse-scheme` | refuse INP17 | a report signed with a scheme v1 does not use |
| `refused` | accept | a switch refused at tick 4120 with the migration's reason |

Laws beside one for each file: `report/one-ascii-line`.

### release

Of [release.md](../release.md): text.

| Vector | Expect | Shows |
|---|---|---|
| `build` | accept | a build association for a one-file module: its image (image/hello as a stand-in) and interface; signed by the test signer (P-384) |
| `certificate` | accept | a signer certificate for channels main and test until 2028-01-01: the test signer's key (P-384), signed by the test root (P-384) |
| `install-aside` | accept | an install record with a checkpoint of each world set aside, one of them beside none older |
| `install-checkpoints` | accept | an install record that keeps one world's first checkpoint, and another's with the one it continued |
| `install-server` | accept | an install record that names its channel server, so the stub and the selector need no argument for it |
| `install-tried` | accept | an install record whose trial stub came with release 2: the active stub's release stays 1 until the trial is promoted |
| `install` | accept | an install record with a trial stub not yet attempted: the selector launches the trial with --trial; two worlds of one family were created on this machine |
| `manifest-1` | accept | the slice's first release on channel test: stand-in stubs for linux and win, both node plans, the slice's world plan, its closure; signed by the test signer (P-384) over every byte above the signature line |
| `manifest-2` | accept | the constant edit's release: sequence 2, parent = manifest-1's name, the world line names plan/slice-constant |
| `refuse-channel` | refuse REL05 | a channel name with a capital |
| `refuse-checkpoint-world` | refuse REL17 | a checkpoint of a world the record does not have |
| `refuse-checkpoint-zero` | refuse REL17 | a checkpoint line that ends in zeros |
| `refuse-crlf` | refuse REL09 | CRLF line endings |
| `refuse-family` | refuse REL01 | a world whose family is 65 bytes |
| `refuse-header` | refuse REL01 | the first line names version 2 |
| `refuse-hex` | refuse REL03 | the signer hash in upper case |
| `refuse-install-damaged` | refuse REL17 | one digit of a world's checkpoint line changed, so that the last line is another record's |
| `refuse-install` | refuse REL17 | attempts 3 |
| `refuse-missing` | refuse REL02 | the signature line is missing |
| `refuse-nonce` | refuse REL03 | a nonce of one byte |
| `refuse-number` | refuse REL04 | the sequence written 01 |
| `refuse-order` | refuse REL06 | stub win listed before stub linux |
| `refuse-parent` | refuse REL08 | sequence 2 with a zero parent |
| `refuse-platform` | refuse REL07 | a stub for platform xbox, which v1 does not have (and which sorts after linux) |
| `refuse-scheme` | refuse REL18 | a manifest signed with a scheme v1 does not use there |
| `refuse-server` | refuse REL17 | a server named by host name, not a.b.c.d:port |
| `refuse-signature-size` | refuse REL03 | a P1363 signature one byte short |
| `refuse-world-order` | refuse REL06 | the worlds out of nonce order |
| `refuse-worlds` | refuse REL32 | 49 worlds, and a launch takes 48 |

Laws beside one for each file: `release/accept`, `release/build-high-s`, `release/canonical-parent`, `release/certificate-high-s`, `release/install-utf8`, `release/manifest-high-s`, `release/one-byte`, `release/refuse-signatures`, `release/selector`, `release/signature`, `release/signatures`, `release/signed`, `release/signing-settings`, `release/tool`.

### ecdsa-p384-sha384

Of [release.md](../release.md): a table of changes to signed vectors, and outside references.

| Vector | Expect | Shows |
|---|---|---|
| `cavp-sigver-p384-sha384.rsp` |  | an outside reference, as published |
| `provenance.txt` |  | Outside references for ECDSA P-384 with SHA-384 (law std/p384-references), retrieved 2026-12-19. |
| `refusals.txt` | every line | Each row applies one change to a signed fixture. |
| `wycheproof-ecdsa_secp384r1_sha384_p1363_test.json` |  | an outside reference, as published |

Laws beside one for each file: `p384/another-key`, `p384/build-byte`, `p384/certificate-byte`, `p384/full-signing-input`, `p384/high-s`, `p384/lease-byte`, `p384/long-point`, `p384/long-signature`, `p384/manifest-byte`, `p384/normalization`, `p384/off-curve`, `p384/off-curve-root`, `p384/prepare-byte`, `p384/prepare-high-s`, `p384/prepare-s-zero`, `p384/prepare-short`, `p384/r-order`, `p384/r-over`, `p384/r-zero`, `p384/report-byte`, `p384/report-long`, `p384/report-r-order`, `p384/s-order`, `p384/s-over`, `p384/s-zero`, `p384/short-point`, `p384/short-signature`, `p384/wire`, `p384/wrong-root-role`, `p384/wrong-signer-role`, `p384/wrong-tag`.

### xxh3-128

Of [layout.md](../layout.md): outside references: the values xxHash publishes.

| Vector | Expect | Shows |
|---|---|---|
| `provenance.txt` |  | Outside references for XXH3's 128-bit form (laws xxh3/reference and std/xxh3), retrieved 2026-12-19. |
| `values.txt` | every line | XXH3's 128-bit values that xxHash publishes for its own tests, for seed 0 and the default secret, at the lengths where the function changes and around them. |

Laws beside one for each file: `xxh3/reference`.

### channel

Of [channel.md](../channel.md): bytes, since HTTP's lines end in CRLF.

| Vector | Expect | Shows |
|---|---|---|
| `build-200` | accept | the signed build association (release/build) |
| `build-get` | accept | asking whether a build_key's outputs exist |
| `head-200-new` | accept | the long-poll woken by release/manifest-2 |
| `head-200` | accept | the head: release/manifest-1, its name as the ETag |
| `head-304` | accept | the wait passed with no new head; the channel omits Content-Length on a 304 (RFC 9110 §8.6 allows it only equal to the 200's) |
| `head-get` | accept | a node asks for channel test's head |
| `head-poll` | accept | the long-poll: 'tell me when the head is not manifest-1', waiting up to 25 s (RFC 9110 §13.1.2, RFC 7240 §4.3) |
| `head-put-200` | accept | the swap succeeded: manifest-2 is the head |
| `head-put-201` | accept | the first release created the channel's head (RFC 9110 §9.3.4) |
| `head-put-412` | accept | another publisher got there first: the head is manifest-2, so recompose and retry |
| `head-put-first` | accept | the channel's first release: only if it has no head |
| `head-put` | accept | publishing manifest-2 by compare-and-swap on manifest-1 (RFC 9110 §13.1.1) |
| `object-200` | accept | the object's bytes, immutable (RFC 8246) |
| `object-206` | accept | the range (RFC 9110 §14) |
| `object-get` | accept | fetching image/hello by its hash |
| `object-head-200` | accept | present: the length, no body |
| `object-head` | accept | is the object present, and how big |
| `object-put-422` | accept | bytes that do not hash to the path's name are refused |
| `object-put` | accept | pushing an object; the server re-hashes it |
| `object-range` | accept | the first 96 bytes: the image's header |
| `refuse-chunked` | refuse CHN04 | a chunked body |
| `refuse-header` | refuse CHN03 | a header line without its colon |
| `refuse-large` | refuse CHN07 | a header block over 8 KiB |
| `refuse-method` | refuse CHN06 | POST to an object, which takes GET, HEAD and PUT |
| `refuse-path` | refuse CHN05 | a path the channel does not have |
| `refuse-truncated` | refuse CHN01 | a request without its final blank line |
| `refuse-version` | refuse CHN02 | an HTTP/1.0 request line |
| `report-200` | accept | report 1, framed by its number and length |
| `report-201` | accept | report number 1 |
| `report-get` | accept | a joiner reads the reports after 0, waiting for one if none |
| `report-post` | accept | the slice's authority reports slice-constant accepted at tick 301 |

Laws beside one for each file: `channel/answer-while-sending`, `channel/builds`, `channel/compare-and-swap`, `channel/head-long-poll`, `channel/linux-directory-sync`, `channel/range`, `channel/refusals`, `channel/refused-body-keeps-its-answer`, `channel/reports`, `channel/restart`, `channel/store-commit`, `channel/stream-length`, `channel/stream-limit`, `channel/tamper`.

### pir

Of [pir.md](../pir.md): PIR text, in `bootstrap/Pir/fixtures`.

| Vector | Expect | Shows |
|---|---|---|
| `control` | accept | Structured control flow for the back ends to lower: an if with merged results, a bounded loop with an index and carried values, a loop that exits early by 'while', and a pure function called from both sim and gpu code. |
| `node` | accept | What only CPU code has (spec/pir.md §3.2), and only the node mostly: a read-only table, a data cell, externals of both kinds, a frame buffer, strided addresses, words threads share, calls through an address, and a function the OS enters. |
| `refuse/atomic-operand` | refuse PIR04 |  |
| `refuse/atomic-sim` | refuse PIR08 |  |
| `refuse/atomic-type` | refuse PIR04 |  |
| `refuse/bound` | refuse PIR07 | A loop whose bound is 0: every loop has a static bound of at least 1. |
| `refuse/builtin-twice` | refuse PIR10 |  |
| `refuse/divisor` | refuse PIR13 |  |
| `refuse/duplicate` | refuse PIR12 | Two functions named @f. |
| `refuse/escaped-fact` | refuse PIR03 |  |
| `refuse/float-sim` | refuse PIR08 | A sim function that computes in f32. |
| `refuse/foreign-sim` | refuse PIR09 |  |
| `refuse/gpu-type` | refuse PIR11 | A fixed value in gpu code: fixed is converted on the CPU before it is pushed. |
| `refuse/least` | refuse PIR13 |  |
| `refuse/lookup` | refuse PIR13 |  |
| `refuse/nonbool-if` | refuse PIR04 |  |
| `refuse/parse` | refuse PIR01 | A missing comma between operands. |
| `refuse/pointer-number` | refuse PIR08 |  |
| `refuse/pure-float` | refuse PIR08 | A sim function calling a pure function that uses floats. |
| `refuse/pure-gpu-type` | refuse PIR11 |  |
| `refuse/pure-rem` | refuse PIR11 |  |
| `refuse/push-layout` | refuse PIR10 | A push block that puts a vec4&lt;f32> at 8, where std430 puts it at 16. |
| `refuse/recursion` | refuse PIR09 | @f calls itself. |
| `refuse/shift` | refuse PIR13 |  |
| `refuse/srem` | refuse PIR11 | A signed remainder in gpu code. |
| `refuse/stack-pure` | refuse PIR08 |  |
| `refuse/stage` | refuse PIR10 | A vertex entry without its @position result. |
| `refuse/table` | refuse PIR04 |  |
| `refuse/terminator` | refuse PIR05 | The function body does not end with return. |
| `refuse/twice` | refuse PIR02 | %b is defined twice. |
| `refuse/types` | refuse PIR04 | add of an i32 and a u32. |
| `refuse/undefined` | refuse PIR03 | %y is defined inside the if region and used after it: no definition reaches the use. |
| `refuse/yield` | refuse PIR06 | The then region yields an f32 where the if declares i32. |
| `shape` | accept | The slice in PIR as spec/pir.md §7 gives it, with the rest step of 32a7ec74d2 (design/claude/core.md §9 is its dated first form). |
| `stripes` | accept | A loop that ends early in one half of the picture and at its bound in the other, its carried values drawn as colours. |

Laws beside one for each file: `pir/clmul`, `pir/control-runs`, `pir/literals`, `pir/push-matches-layout`, `pir/slice-lowers-to-shape`, `pir/ssa-use-type`, `pir/tick-runs`, `pir/xcr0`.

### std

Of [release.md](../release.md): laws alone: std's hashes and signatures against .NET's and the outside references above.

Laws: `std/p384-bench`, `std/p384-encodings`, `std/p384-references`, `std/p384-verify`, `std/processor-floor`, `std/processor-probe`, `std/sha256-bench`, `std/sha256-paths`, `std/sha384`, `std/sha384-bench`, `std/xxh3`.
