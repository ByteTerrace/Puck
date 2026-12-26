# Section coverage

All 340 headings in the 21 edited pages are listed, including the 21 page titles. Line ranges start at the heading and stop before the next heading of any level. They include examples and tables. The linked evidence ledgers group adjacent claims that share a producer, consumer or test. The last column includes dependent decisions from other pages. A dash means no separate decision was identified there. See the [file inventory](inventory.md#files) for the 16 read-only files.

<a id="readme"></a>

## spec/README.md

[Open the page](../spec/README.md) · Evidence ledger for [reference](reference-inventory.md#readmemd-authormd-and-wordsmd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–7 | [Puck vNext specifications](../spec/README.md#puck-vnext-specifications) | — |
| 8–22 | [How the components work together](../spec/README.md#how-the-components-work-together) | — |
| 23–35 | [Find a contract](../spec/README.md#find-a-contract) | — |
| 36–60 | [Conventions](../spec/README.md#conventions) | [W08](discrepancies.md#w08), [W09](discrepancies.md#w09), [W14](discrepancies.md#w14) |
| 61–66 | [Related resources](../spec/README.md#related-resources) | — |

<a id="abi"></a>

## spec/abi.md

[Open the page](../spec/abi.md) · Evidence ledger for [platform](platform-inventory.md) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–11 | [ABI](../spec/abi.md#abi) | — |
| 12–13 | [1. The Puck ABI](../spec/abi.md#1-the-puck-abi) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 14–35 | ↳ [Choose an instruction set](../spec/abi.md#choose-an-instruction-set) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 36–57 | ↳ [Pass arguments and return results](../spec/abi.md#pass-arguments-and-return-results) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 58–83 | ↳ [Preserve registers and stack state](../spec/abi.md#preserve-registers-and-stack-state) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 84–102 | ↳ [Large values in internal calls](../spec/abi.md#large-values-in-internal-calls) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 103–122 | ↳ [Below the stack pointer](../spec/abi.md#below-the-stack-pointer) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 123–135 | ↳ [Entry points](../spec/abi.md#entry-points) | [P31](discrepancies.md#p31) |
| 136–165 | ↳ [Tick and migration records](../spec/abi.md#tick-and-migration-records) | [P31](discrepancies.md#p31) |
| 166–212 | ↳ [Boot record](../spec/abi.md#boot-record) | [P31](discrepancies.md#p31) |
| 213–223 | [2. Foreign thunks](../spec/abi.md#2-foreign-thunks) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 224–236 | ↳ [Outbound calls](../spec/abi.md#outbound-calls) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 237–246 | ↳ [Inbound calls](../spec/abi.md#inbound-calls) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 247–253 | [3. Calling into the image](../spec/abi.md#3-calling-into-the-image) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 254–279 | [4. Signatures and their hashes](../spec/abi.md#4-signatures-and-their-hashes) | [P36](discrepancies.md#p36), [P37](discrepancies.md#p37) |
| 280–342 | [5. The HostTable, v1](../spec/abi.md#5-the-hosttable-v1) | [P04](discrepancies.md#p04), [P16](discrepancies.md#p16), [P22](discrepancies.md#p22), [P32](discrepancies.md#p32), [P33](discrepancies.md#p33), [P38](discrepancies.md#p38), [P39](discrepancies.md#p39), [R2](discrepancies.md#r2) |
| 343–352 | ↳ [Diagnostics, time and system services](../spec/abi.md#diagnostics-time-and-system-services) | [P04](discrepancies.md#p04), [P16](discrepancies.md#p16), [P22](discrepancies.md#p22), [P32](discrepancies.md#p32), [P33](discrepancies.md#p33), [P38](discrepancies.md#p38), [P39](discrepancies.md#p39), [R2](discrepancies.md#r2) |
| 353–380 | ↳ [Read, store and map objects](../spec/abi.md#read-store-and-map-objects) | [P04](discrepancies.md#p04), [P16](discrepancies.md#p16), [P22](discrepancies.md#p22), [P32](discrepancies.md#p32), [P33](discrepancies.md#p33), [P38](discrepancies.md#p38), [P39](discrepancies.md#p39), [R2](discrepancies.md#r2) |
| 381–402 | ↳ [Memory and threads](../spec/abi.md#memory-and-threads) | [P04](discrepancies.md#p04), [P16](discrepancies.md#p16), [P22](discrepancies.md#p22), [P32](discrepancies.md#p32), [P33](discrepancies.md#p33), [P38](discrepancies.md#p38), [P39](discrepancies.md#p39), [R2](discrepancies.md#r2) |
| 403–440 | ↳ [Startup, shutdown and saves](../spec/abi.md#startup-shutdown-and-saves) | [P04](discrepancies.md#p04), [P16](discrepancies.md#p16), [P22](discrepancies.md#p22), [P32](discrepancies.md#p32), [P33](discrepancies.md#p33), [P38](discrepancies.md#p38), [P39](discrepancies.md#p39), [R2](discrepancies.md#r2) |
| 441–442 | [6. Gates and retirement epochs](../spec/abi.md#6-gates-and-retirement-epochs) | [P05](discrepancies.md#p05), [P06](discrepancies.md#p06), [P34](discrepancies.md#p34), [P35](discrepancies.md#p35), [P39](discrepancies.md#p39) |
| 443–462 | ↳ [Callbacks](../spec/abi.md#callbacks) | [P05](discrepancies.md#p05), [P06](discrepancies.md#p06), [P34](discrepancies.md#p34), [P35](discrepancies.md#p35), [P39](discrepancies.md#p39) |
| 463–478 | ↳ [Node takeover](../spec/abi.md#node-takeover) | [P05](discrepancies.md#p05), [P06](discrepancies.md#p06), [P34](discrepancies.md#p34), [P35](discrepancies.md#p35), [P39](discrepancies.md#p39) |
| 479–488 | ↳ [Retiring a world mapping](../spec/abi.md#retiring-a-world-mapping) | [P05](discrepancies.md#p05), [P06](discrepancies.md#p06), [P34](discrepancies.md#p34), [P35](discrepancies.md#p35), [P39](discrepancies.md#p39) |
| 489–496 | [7. The data-import cell](../spec/abi.md#7-the-data-import-cell) | [P05](discrepancies.md#p05), [P06](discrepancies.md#p06), [P34](discrepancies.md#p34), [P35](discrepancies.md#p35), [P39](discrepancies.md#p39) |
| 497–512 | [8. Parallel loops](../spec/abi.md#8-parallel-loops) | [P24](discrepancies.md#p24), [P33](discrepancies.md#p33) |
| 513–525 | ↳ [Scheduling and completion](../spec/abi.md#scheduling-and-completion) | [P24](discrepancies.md#p24), [P33](discrepancies.md#p33) |
| 526–536 | ↳ [Early exits and faults](../spec/abi.md#early-exits-and-faults) | [P24](discrepancies.md#p24), [P33](discrepancies.md#p33) |
| 537–550 | [9. Runtime faults in world code](../spec/abi.md#9-runtime-faults-in-world-code) | [P24](discrepancies.md#p24), [P33](discrepancies.md#p33) |

<a id="arithmetic"></a>

## spec/arithmetic.md

[Open the page](../spec/arithmetic.md) · Evidence ledger for [reference](reference-inventory.md#arithmeticmd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–13 | [Arithmetic](../spec/arithmetic.md#arithmetic) | — |
| 14–32 | [1. Notation](../spec/arithmetic.md#1-notation) | [A2](discrepancies.md#a2), [A3](discrepancies.md#a3) |
| 33–45 | [2. Fixed point](../spec/arithmetic.md#2-fixed-point) | [A2](discrepancies.md#a2), [A3](discrepancies.md#a3) |
| 46–54 | ↳ [Fixed formulas](../spec/arithmetic.md#fixed-formulas) | [A2](discrepancies.md#a2), [A3](discrepancies.md#a3) |
| 55–72 | ↳ ↳ [Precision limits](../spec/arithmetic.md#precision-limits) | [A2](discrepancies.md#a2), [A3](discrepancies.md#a3) |
| 73–93 | ↳ ↳ [Where rounding occurs](../spec/arithmetic.md#where-rounding-occurs) | [A2](discrepancies.md#a2), [A3](discrepancies.md#a3) |
| 94–107 | ↳ ↳ [Division and square roots](../spec/arithmetic.md#division-and-square-roots) | [A2](discrepancies.md#a2), [A3](discrepancies.md#a3) |
| 108–122 | ↳ ↳ [Comparisons](../spec/arithmetic.md#comparisons) | [A2](discrepancies.md#a2), [A3](discrepancies.md#a3) |
| 123–150 | ↳ [Operations on stored values](../spec/arithmetic.md#operations-on-stored-values) | [A3](discrepancies.md#a3) |
| 151–174 | ↳ [Conversions](../spec/arithmetic.md#conversions) | [A3](discrepancies.md#a3) |
| 175–184 | ↳ [Turns](../spec/arithmetic.md#turns) | [P09](discrepancies.md#p09), [P10](discrepancies.md#p10) |
| 185–195 | ↳ [Vectors](../spec/arithmetic.md#vectors) | [P09](discrepancies.md#p09), [P10](discrepancies.md#p10) |
| 196–205 | ↳ [Rotations](../spec/arithmetic.md#rotations) | [P09](discrepancies.md#p09), [P10](discrepancies.md#p10) |
| 206–229 | [3. Integers](../spec/arithmetic.md#3-integers) | [A1](discrepancies.md#a1), [A3](discrepancies.md#a3), [A4](discrepancies.md#a4), [L12](discrepancies.md#l12) |
| 230–241 | ↳ [Bit operations and comparisons](../spec/arithmetic.md#bit-operations-and-comparisons) | [A1](discrepancies.md#a1), [A3](discrepancies.md#a3), [A4](discrepancies.md#a4), [L12](discrepancies.md#l12) |
| 242–251 | ↳ [Products, checksums and ordering](../spec/arithmetic.md#products-checksums-and-ordering) | [A1](discrepancies.md#a1), [A3](discrepancies.md#a3), [A4](discrepancies.md#a4), [L12](discrepancies.md#l12) |
| 252–260 | ↳ [Bit placement, overflow and conversions](../spec/arithmetic.md#bit-placement-overflow-and-conversions) | [A1](discrepancies.md#a1), [A3](discrepancies.md#a3), [A4](discrepancies.md#a4), [L12](discrepancies.md#l12) |
| 261–269 | [4. Random draws](../spec/arithmetic.md#4-random-draws) | [A5](discrepancies.md#a5) |
| 270–282 | ↳ [Computing a block](../spec/arithmetic.md#computing-a-block) | [A5](discrepancies.md#a5) |
| 283–302 | ↳ [Selecting a word](../spec/arithmetic.md#selecting-a-word) | [A5](discrepancies.md#a5) |
| 303–310 | ↳ [Sequential and indexed draws](../spec/arithmetic.md#sequential-and-indexed-draws) | [A5](discrepancies.md#a5) |

<a id="author"></a>

## spec/author.md

[Open the page](../spec/author.md) · Evidence ledger for [reference](reference-inventory.md#readmemd-authormd-and-wordsmd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–11 | [Make a world](../spec/author.md#make-a-world) | — |
| 12–34 | [Set up](../spec/author.md#set-up) | — |
| 35–75 | [The ferry](../spec/author.md#the-ferry) | — |
| 76–92 | ↳ [Check the crossing](../spec/author.md#check-the-crossing) | — |
| 93–105 | ↳ [Connect the controller and the display](../spec/author.md#connect-the-controller-and-the-display) | — |
| 106–121 | [Change speed during a crossing](../spec/author.md#change-speed-during-a-crossing) | [W17](discrepancies.md#w17) |
| 122–135 | ↳ [Without a screen or controller](../spec/author.md#without-a-screen-or-controller) | [W17](discrepancies.md#w17) |
| 136–148 | ↳ [Mend a world that stopped](../spec/author.md#mend-a-world-that-stopped) | [D1](discrepancies.md#d1) |

<a id="budget"></a>

## spec/budget.md

[Open the page](../spec/budget.md) · Evidence ledger for [worlds](worlds-inventory.md#budget) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–8 | [Budget](../spec/budget.md#budget) | — |
| 9–28 | [1. What a world declares](../spec/budget.md#1-what-a-world-declares) | — |
| 29–51 | [2. The plan's budget section](../spec/budget.md#2-the-plans-budget-section) | [W01](discrepancies.md#w01), [W03](discrepancies.md#w03), [W12](discrepancies.md#w12), [L13](discrepancies.md#l13) |
| 52–109 | ↳ [Reading an estimate](../spec/budget.md#reading-an-estimate) | [W01](discrepancies.md#w01), [W03](discrepancies.md#w03), [W12](discrepancies.md#w12), [L13](discrepancies.md#l13) |
| 110–148 | [3. CPU memory requirements](../spec/budget.md#3-cpu-memory-requirements) | [P04](discrepancies.md#p04), [P11](discrepancies.md#p11) |
| 149–158 | [4. GPU memory requirements and driver checks](../spec/budget.md#4-gpu-memory-requirements-and-driver-checks) | [P04](discrepancies.md#p04), [P11](discrepancies.md#p11) |
| 159–193 | [5. Node pools and admission](../spec/budget.md#5-node-pools-and-admission) | [W12](discrepancies.md#w12), [P05](discrepancies.md#p05) |
| 194–198 | [6. Memory outside the pools](../spec/budget.md#6-memory-outside-the-pools) | [W02](discrepancies.md#w02) |

<a id="channel"></a>

## spec/channel.md

[Open the page](../spec/channel.md) · Evidence ledger for [reference](reference-inventory.md#channelmd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–18 | [Channel](../spec/channel.md#channel) | — |
| 19–49 | [1. Messages](../spec/channel.md#1-messages) | [C1](discrepancies.md#c1), [C2](discrepancies.md#c2) |
| 50–61 | [2. The head: `GET /c/<channel>/head`](../spec/channel.md#2-the-head-get-cchannelhead) | — |
| 62–81 | [3. Publishing a head: `PUT /c/<channel>/head`](../spec/channel.md#3-publishing-a-head-put-cchannelhead) | [C3](discrepancies.md#c3) |
| 82–93 | [4. Objects: `/o/<hash>`](../spec/channel.md#4-objects-ohash) | [C1](discrepancies.md#c1), [C4](discrepancies.md#c4), [R3](discrepancies.md#r3) |
| 94–108 | ↳ [Download limits and recovery](../spec/channel.md#download-limits-and-recovery) | [C1](discrepancies.md#c1), [C4](discrepancies.md#c4), [R3](discrepancies.md#r3) |
| 109–121 | ↳ [Publishing files to the local store](../spec/channel.md#publishing-files-to-the-local-store) | [C1](discrepancies.md#c1), [C4](discrepancies.md#c4), [R3](discrepancies.md#r3) |
| 122–144 | [5. Build associations: `/d/<build_key>`](../spec/channel.md#5-build-associations-dbuild_key) | [C3](discrepancies.md#c3) |
| 145–156 | [6. Reports: `/r/<channel>`](../spec/channel.md#6-reports-rchannel) | — |

<a id="executables"></a>

## spec/executables.md

[Open the page](../spec/executables.md) · Evidence ledger for [platform](platform-inventory.md) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–7 | [Executables](../spec/executables.md#executables) | — |
| 8–15 | [1. The image](../spec/executables.md#1-the-image) | [P01](discrepancies.md#p01), [P02](discrepancies.md#p02) |
| 16–31 | ↳ [Addressing and imports](../spec/executables.md#addressing-and-imports) | [P01](discrepancies.md#p01), [P02](discrepancies.md#p02) |
| 32–50 | ↳ [Stack unwinding](../spec/executables.md#stack-unwinding) | [P01](discrepancies.md#p01), [P02](discrepancies.md#p02) |
| 51–76 | [2. ELF64 (x86-64 Linux)](../spec/executables.md#2-elf64-x86-64-linux) | [P02](discrepancies.md#p02) |
| 77–90 | [3. PE32+ (Windows)](../spec/executables.md#3-pe32-windows) | — |
| 91–104 | ↳ [Identity and restamping](../spec/executables.md#identity-and-restamping) | — |

<a id="frame"></a>

## spec/frame.md

[Open the page](../spec/frame.md) · Evidence ledger for [platform](platform-inventory.md) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–14 | [Frame](../spec/frame.md#frame) | — |
| 15–25 | [1. The Vulkan executor](../spec/frame.md#1-the-vulkan-executor) | [P07](discrepancies.md#p07) |
| 26–32 | ↳ [Acquire and present](../spec/frame.md#acquire-and-present) | [P07](discrepancies.md#p07) |
| 33–48 | ↳ [Replace a swapchain](../spec/frame.md#replace-a-swapchain) | [P07](discrepancies.md#p07) |
| 49–65 | ↳ [Retire old images and semaphores](../spec/frame.md#retire-old-images-and-semaphores) | [P07](discrepancies.md#p07) |
| 66–80 | ↳ [Drain pending work](../spec/frame.md#drain-pending-work) | [P07](discrepancies.md#p07) |
| 81–112 | [2. The GPU subset](../spec/frame.md#2-the-gpu-subset) | [P08](discrepancies.md#p08) |
| 113–120 | [3. What a shader reads](../spec/frame.md#3-what-a-shader-reads) | [P09](discrepancies.md#p09), [P10](discrepancies.md#p10) |
| 121–140 | ↳ [Read snapshot fields](../spec/frame.md#read-snapshot-fields) | [P09](discrepancies.md#p09), [P10](discrepancies.md#p10) |
| 141–161 | ↳ [Push constants](../spec/frame.md#push-constants) | [P09](discrepancies.md#p09), [P10](discrepancies.md#p10) |
| 162–192 | [4. The frame program](../spec/frame.md#4-the-frame-program) | [L4](discrepancies.md#l4), [P11](discrepancies.md#p11), [P23](discrepancies.md#p23), [W06](discrepancies.md#w06) |
| 193–205 | ↳ [Dispatch compute passes](../spec/frame.md#dispatch-compute-passes) | [L4](discrepancies.md#l4), [P11](discrepancies.md#p11), [P23](discrepancies.md#p23), [W06](discrepancies.md#w06) |
| 206–231 | ↳ [Render graphics passes](../spec/frame.md#render-graphics-passes) | [L4](discrepancies.md#l4), [P11](discrepancies.md#p11), [P23](discrepancies.md#p23), [W06](discrepancies.md#w06) |
| 232–255 | [5. The frame thread](../spec/frame.md#5-the-frame-thread) | [P12](discrepancies.md#p12) |
| 256–282 | [6. Present timing and pacing](../spec/frame.md#6-present-timing-and-pacing) | [P13](discrepancies.md#p13) |
| 283–292 | ↳ [Choose the simulation time to draw](../spec/frame.md#choose-the-simulation-time-to-draw) | [P13](discrepancies.md#p13) |
| 293–312 | [7. GPU timing by pass](../spec/frame.md#7-gpu-timing-by-pass) | [P14](discrepancies.md#p14) |

<a id="identity"></a>

## spec/identity.md

[Open the page](../spec/identity.md) · Evidence ledger for [reference](reference-inventory.md#identitymd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–18 | [Credentials and storage](../spec/identity.md#credentials-and-storage) | — |
| 19–32 | [1. Credentials and grants](../spec/identity.md#1-credentials-and-grants) | [I2](discrepancies.md#i2), [I3](discrepancies.md#i3), [I4](discrepancies.md#i4), [I7](discrepancies.md#i7) |
| 33–53 | ↳ [Scope, refresh and fallback](../spec/identity.md#scope-refresh-and-fallback) | [I2](discrepancies.md#i2), [I3](discrepancies.md#i3), [I4](discrepancies.md#i4), [I7](discrepancies.md#i7) |
| 54–72 | [2. HTTP requests and retries](../spec/identity.md#2-http-requests-and-retries) | [I1](discrepancies.md#i1), [I5](discrepancies.md#i5), [I7](discrepancies.md#i7) |
| 73–102 | [3. Storage operations](../spec/identity.md#3-storage-operations) | [I6](discrepancies.md#i6) |
| 103–112 | [4. Data retention and storage](../spec/identity.md#4-data-retention-and-storage) | [I5](discrepancies.md#i5) |
| 113–126 | [5. Security and caller responsibilities](../spec/identity.md#5-security-and-caller-responsibilities) | [I5](discrepancies.md#i5) |
| 127–132 | [6. Platform services](../spec/identity.md#6-platform-services) | [I5](discrepancies.md#i5) |

<a id="image"></a>

## spec/image.md

[Open the page](../spec/image.md) · Evidence ledger for [platform](platform-inventory.md) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–7 | [Image](../spec/image.md#image) | — |
| 8–15 | [1. Image contents](../spec/image.md#1-image-contents) | [P03](discrepancies.md#p03) |
| 16–44 | [2. Layout of the file](../spec/image.md#2-layout-of-the-file) | [P03](discrepancies.md#p03) |
| 45–62 | ↳ [Imports and exports](../spec/image.md#imports-and-exports) | [P03](discrepancies.md#p03) |
| 63–73 | ↳ [Unwind data](../spec/image.md#unwind-data) | [P03](discrepancies.md#p03) |
| 74–96 | ↳ [Validation order](../spec/image.md#validation-order) | [P03](discrepancies.md#p03) |
| 97–116 | [3. Mapped layout](../spec/image.md#3-mapped-layout) | [P04](discrepancies.md#p04) |
| 117–124 | [4. Mapped bindings](../spec/image.md#4-mapped-bindings) | [P04](discrepancies.md#p04) |
| 125–148 | [5. The two-phase map (`host.map`)](../spec/image.md#5-the-two-phase-map-hostmap) | [P04](discrepancies.md#p04) |
| 149–155 | [6. Loader errors](../spec/image.md#6-loader-errors) | [P04](discrepancies.md#p04) |
| 156–166 | [7. Retirement](../spec/image.md#7-retirement) | [P05](discrepancies.md#p05), [P06](discrepancies.md#p06), [P35](discrepancies.md#p35) |

<a id="input"></a>

## spec/input.md

[Open the page](../spec/input.md) · Evidence ledger for [worlds](worlds-inventory.md#input) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–15 | [Input](../spec/input.md#input) | — |
| 16–34 | [1. Identities](../spec/input.md#1-identities) | [W16](discrepancies.md#w16) |
| 35–73 | [2. `TickInput`](../spec/input.md#2-tickinput) | [W04 / L1](discrepancies.md#w04), [W05](discrepancies.md#w05), [W26](discrepancies.md#w26), [W15](discrepancies.md#w15), [W17](discrepancies.md#w17) |
| 74–93 | ↳ [Record and replay](../spec/input.md#record-and-replay) | [W04 / L1](discrepancies.md#w04), [W05](discrepancies.md#w05), [W26](discrepancies.md#w26), [W15](discrepancies.md#w15), [W17](discrepancies.md#w17) |
| 94–110 | [3. The chain](../spec/input.md#3-the-chain) | [W26](discrepancies.md#w26), [W04 / L1](discrepancies.md#w04) |
| 111–141 | [4. Lease and checkpoint](../spec/input.md#4-lease-and-checkpoint) | [W16](discrepancies.md#w16), [W25](discrepancies.md#w25), [R1](discrepancies.md#r1), [R2](discrepancies.md#r2) |
| 142–169 | ↳ [Resume a world](../spec/input.md#resume-a-world) | [W16](discrepancies.md#w16), [W25](discrepancies.md#w25), [R1](discrepancies.md#r1), [R2](discrepancies.md#r2) |
| 170–195 | [5. Ports](../spec/input.md#5-ports) | [W05](discrepancies.md#w05), [L8](discrepancies.md#l8) |
| 196–205 | ↳ [Reading a state field](../spec/input.md#reading-a-state-field) | [W05](discrepancies.md#w05), [L8](discrepancies.md#l8) |
| 206–269 | ↳ [Questions and answers](../spec/input.md#questions-and-answers) | [W05](discrepancies.md#w05), [L8](discrepancies.md#l8) |
| 270–305 | ↳ [A question that starts a world](../spec/input.md#a-question-that-starts-a-world) | [W10](discrepancies.md#w10), [W17](discrepancies.md#w17), [W25](discrepancies.md#w25) |
| 306–338 | ↳ [A world for each key](../spec/input.md#a-world-for-each-key) | [W10](discrepancies.md#w10), [W17](discrepancies.md#w17), [W25](discrepancies.md#w25) |
| 339–347 | ↳ [Transferring an item between worlds](../spec/input.md#transferring-an-item-between-worlds) | [W10](discrepancies.md#w10), [W17](discrepancies.md#w17), [W25](discrepancies.md#w25) |
| 348–355 | ↳ [Pending questions during a plan change](../spec/input.md#pending-questions-during-a-plan-change) | [W10](discrepancies.md#w10), [W17](discrepancies.md#w17), [W25](discrepancies.md#w25) |
| 356–399 | [6. Prepare, switch and report](../spec/input.md#6-prepare-switch-and-report) | [W10](discrepancies.md#w10) |
| 400–408 | [7. Devices and players](../spec/input.md#7-devices-and-players) | [W23](discrepancies.md#w23), [W24](discrepancies.md#w24), [P19](discrepancies.md#p19), [P20](discrepancies.md#p20) |
| 409–441 | ↳ [Event buffer](../spec/input.md#event-buffer) | [W23](discrepancies.md#w23), [W24](discrepancies.md#w24), [P19](discrepancies.md#p19), [P20](discrepancies.md#p20) |
| 442–481 | ↳ [Event codes](../spec/input.md#event-codes) | [W23](discrepancies.md#w23), [W24](discrepancies.md#w24), [P19](discrepancies.md#p19), [P20](discrepancies.md#p20) |
| 482–512 | ↳ [Platform input drivers](../spec/input.md#platform-input-drivers) | [W23](discrepancies.md#w23), [W24](discrepancies.md#w24), [P19](discrepancies.md#p19), [P20](discrepancies.md#p20) |
| 513–567 | ↳ [Player input for each tick](../spec/input.md#player-input-for-each-tick) | [L3](discrepancies.md#l3), [W18](discrepancies.md#w18), [W19](discrepancies.md#w19), [W22](discrepancies.md#w22), [W23](discrepancies.md#w23) |
| 568–640 | ↳ [Who has the focus](../spec/input.md#who-has-the-focus) | [L3](discrepancies.md#l3), [W18](discrepancies.md#w18), [W19](discrepancies.md#w19), [W22](discrepancies.md#w22), [W23](discrepancies.md#w23) |
| 641–664 | ↳ [Where a player is](../spec/input.md#where-a-player-is) | [L3](discrepancies.md#l3), [W18](discrepancies.md#w18), [W19](discrepancies.md#w19), [W22](discrepancies.md#w22), [W23](discrepancies.md#w23) |
| 665–688 | ↳ [Transferring a player between worlds](../spec/input.md#transferring-a-player-between-worlds) | [L3](discrepancies.md#l3), [W18](discrepancies.md#w18), [W19](discrepancies.md#w19), [W22](discrepancies.md#w22), [W23](discrepancies.md#w23) |
| 689–707 | [8. Device requests and other world exports](../spec/input.md#8-device-requests-and-other-world-exports) | [W19](discrepancies.md#w19), [W20](discrepancies.md#w20) |
| 708–732 | ↳ [Audio timing](../spec/input.md#audio-timing) | [W19](discrepancies.md#w19), [W20](discrepancies.md#w20) |
| 733–751 | [9. Datagrams between machines](../spec/input.md#9-datagrams-between-machines) | [W15](discrepancies.md#w15), [W21](discrepancies.md#w21), [P21](discrepancies.md#p21) |

<a id="json"></a>

## spec/json.md

[Open the page](../spec/json.md) · Evidence ledger for [reference](reference-inventory.md#jsonmd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–18 | [JSON](../spec/json.md#json) | — |
| 19–20 | [Four programs](../spec/json.md#four-programs) | [J1](discrepancies.md#j1) |
| 21–48 | ↳ [Validate settings](../spec/json.md#validate-settings) | [J1](discrepancies.md#j1) |
| 49–76 | ↳ [Write world state](../spec/json.md#write-world-state) | [J1](discrepancies.md#j1) |
| 77–110 | ↳ [Extract selected values](../spec/json.md#extract-selected-values) | [J1](discrepancies.md#j1) |
| 111–127 | ↳ [Load a table at compile time](../spec/json.md#load-a-table-at-compile-time) | [J1](discrepancies.md#j1) |
| 128–140 | ↳ [Keep the source bytes alive](../spec/json.md#keep-the-source-bytes-alive) | [J1](discrepancies.md#j1) |
| 141–161 | [Input syntax and validation](../spec/json.md#input-syntax-and-validation) | [J1](discrepancies.md#j1) |
| 162–173 | ↳ [Diagnose a failed read](../spec/json.md#diagnose-a-failed-read) | — |
| 174–197 | [Numbers](../spec/json.md#numbers) | [J2](discrepancies.md#j2) |
| 198–223 | [Types](../spec/json.md#types) | [J1](discrepancies.md#j1), [J3](discrepancies.md#j3) |
| 224–238 | ↳ [Field names, defaults and constraints](../spec/json.md#field-names-defaults-and-constraints) | [J1](discrepancies.md#j1), [J3](discrepancies.md#j3) |
| 239–262 | ↳ [Custom representations](../spec/json.md#custom-representations) | [J1](discrepancies.md#j1), [J3](discrepancies.md#j3) |
| 263–279 | [Output formats](../spec/json.md#output-formats) | [J2](discrepancies.md#j2), [J3](discrepancies.md#j3), [J5](discrepancies.md#j5) |
| 280–289 | ↳ [Buffers and streaming](../spec/json.md#buffers-and-streaming) | [J2](discrepancies.md#j2), [J3](discrepancies.md#j3), [J5](discrepancies.md#j5) |
| 290–309 | [Limits](../spec/json.md#limits) | [J1](discrepancies.md#j1), [J4](discrepancies.md#j4), [J5](discrepancies.md#j5) |

<a id="lang"></a>

## spec/lang.md

[Open the page](../spec/lang.md) · Evidence ledger for [language](language-inventory.md#speclangmd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–29 | [Language reference](../spec/lang.md#language-reference) | — |
| 30–65 | [1. Source and drawing](../spec/lang.md#1-source-and-drawing) | [L2](discrepancies.md#l2) |
| 66–136 | ↳ [Passes](../spec/lang.md#passes) | [L4](discrepancies.md#l4), [P11](discrepancies.md#p11), [P23](discrepancies.md#p23) |
| 137–166 | [2. Migration](../spec/lang.md#2-migration) | [W10](discrepancies.md#w10), [W11](discrepancies.md#w11) |
| 167–173 | [3. Seats](../spec/lang.md#3-seats) | [L3](discrepancies.md#l3), [W18](discrepancies.md#w18) |
| 174–175 | [4. Values and control](../spec/lang.md#4-values-and-control) | — |
| 176–244 | ↳ [Types and literals](../spec/lang.md#types-and-literals) | [L2](discrepancies.md#l2), [L12](discrepancies.md#l12) |
| 245–282 | ↳ [Ranges](../spec/lang.md#ranges) | [L2](discrepancies.md#l2), [L12](discrepancies.md#l12) |
| 283–396 | ↳ ↳ [How the checker infers ranges](../spec/lang.md#how-the-checker-infers-ranges) | [L2](discrepancies.md#l2), [L12](discrepancies.md#l12) |
| 397–467 | ↳ [Bindings and calls](../spec/lang.md#bindings-and-calls) | — |
| 468–532 | ↳ [Facts](../spec/lang.md#facts) | — |
| 533–577 | ↳ [Recursive functions](../spec/lang.md#recursive-functions) | [L5](discrepancies.md#l5) |
| 578–600 | ↳ [Functions that give memory back](../spec/lang.md#functions-that-give-memory-back) | [L11](discrepancies.md#l11) |
| 601–654 | ↳ [Functions for several types](../spec/lang.md#functions-for-several-types) | — |
| 655–688 | ↳ [Compile-time callbacks](../spec/lang.md#compile-time-callbacks) | — |
| 689–713 | ↳ ↳ [Optional callbacks](../spec/lang.md#optional-callbacks) | — |
| 714–784 | ↳ [Constant tables of functions](../spec/lang.md#constant-tables-of-functions) | [L5](discrepancies.md#l5) |
| 785–832 | ↳ [Generic functions over any value type](../spec/lang.md#generic-functions-over-any-value-type) | — |
| 833–876 | ↳ [Values as JSON](../spec/lang.md#values-as-json) | [J1](discrepancies.md#j1), [J3](discrepancies.md#j3) |
| 877–915 | ↳ [Match](../spec/lang.md#match) | — |
| 916–949 | ↳ [A match as a value](../spec/lang.md#a-match-as-a-value) | — |
| 950–992 | ↳ [Queries](../spec/lang.md#queries) | — |
| 993–1079 | ↳ [Operators and loops](../spec/lang.md#operators-and-loops) | [L2](discrepancies.md#l2), [A2](discrepancies.md#a2), [P27](discrepancies.md#p27) |
| 1080–1126 | ↳ ↳ [Blocks](../spec/lang.md#blocks) | — |
| 1127–1136 | ↳ ↳ [Integers of 256 bits](../spec/lang.md#integers-of-256-bits) | — |
| 1137–1234 | ↳ [Built-ins](../spec/lang.md#built-ins) | [L6](discrepancies.md#l6), [A1](discrepancies.md#a1), [A4](discrepancies.md#a4), [P27](discrepancies.md#p27) |
| 1235–1262 | ↳ [Random draws](../spec/lang.md#random-draws) | [A5](discrepancies.md#a5) |
| 1263–1271 | [5. Node and stub code](../spec/lang.md#5-node-and-stub-code) | — |
| 1272–1308 | ↳ [Memory and processors](../spec/lang.md#memory-and-processors) | [L10](discrepancies.md#l10) |
| 1309–1326 | ↳ [Foreign calls](../spec/lang.md#foreign-calls) | [P36](discrepancies.md#p36) |
| 1327–1370 | [6. Arrays and references](../spec/lang.md#6-arrays-and-references) | [L2](discrepancies.md#l2) |
| 1371–1413 | ↳ [Populations](../spec/lang.md#populations) | [L7](discrepancies.md#l7) |
| 1414–1427 | [7. Nodes](../spec/lang.md#7-nodes) | [W12](discrepancies.md#w12) |
| 1428–1456 | [8. Worlds](../spec/lang.md#8-worlds) | [L3](discrepancies.md#l3) |
| 1457–1465 | ↳ [Data](../spec/lang.md#data) | [W04 / L1](discrepancies.md#w04), [L8](discrepancies.md#l8) |
| 1466–1547 | ↳ [Scripts](../spec/lang.md#scripts) | [L9](discrepancies.md#l9), [D1](discrepancies.md#d1) |
| 1548–1601 | ↳ [Ports](../spec/lang.md#ports) | [L8](discrepancies.md#l8), [W05](discrepancies.md#w05) |
| 1602–1623 | [9. Interfaces](../spec/lang.md#9-interfaces) | — |
| 1624–1653 | [10. Exports, enums and flag sets](../spec/lang.md#10-exports-enums-and-flag-sets) | — |
| 1654–1655 | [11. Views](../spec/lang.md#11-views) | — |
| 1656–1695 | ↳ [Access](../spec/lang.md#access) | — |
| 1696–1733 | ↳ [Room from a source](../spec/lang.md#room-from-a-source) | [L11](discrepancies.md#l11) |
| 1734–1803 | ↳ [Failure](../spec/lang.md#failure) | [L8](discrepancies.md#l8), [L11](discrepancies.md#l11), [L12](discrepancies.md#l12) |
| 1804–1938 | ↳ [Proofs and lifetimes](../spec/lang.md#proofs-and-lifetimes) | [L8](discrepancies.md#l8), [L11](discrepancies.md#l11), [L12](discrepancies.md#l12) |
| 1939–1943 | [Formatting](../spec/lang.md#formatting) | — |
| 1944–2038 | [Documentation](../spec/lang.md#documentation) | [L14](discrepancies.md#l14), [D3](discrepancies.md#d3) |
| 2039–2095 | ↳ [What is the same](../spec/lang.md#what-is-the-same) | — |
| 2096–2105 | ↳ ↳ [Round trips](../spec/lang.md#round-trips) | — |
| 2106–2238 | ↳ ↳ [What the arrow changes](../spec/lang.md#what-the-arrow-changes) | — |
| 2239–2303 | ↳ ↳ [Operator rewrite rules](../spec/lang.md#operator-rewrite-rules) | [L15](discrepancies.md#l15) |
| 2304–2315 | ↳ ↳ ↳ [Proving a rule for all supported types](../spec/lang.md#proving-a-rule-for-all-supported-types) | [L15](discrepancies.md#l15) |
| 2316–2364 | ↳ ↳ ↳ [Why rewriting terminates](../spec/lang.md#why-rewriting-terminates) | [L15](discrepancies.md#l15) |
| 2365–2389 | ↳ [What a function usually gets](../spec/lang.md#what-a-function-usually-gets) | [L13](discrepancies.md#l13) |
| 2390–2405 | [Diagnostics](../spec/lang.md#diagnostics) | [D2](discrepancies.md#d2), [A3](discrepancies.md#a3) |

<a id="layout"></a>

## spec/layout.md

[Open the page](../spec/layout.md) · Evidence ledger for [worlds](worlds-inventory.md#layout) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–13 | [Layout](../spec/layout.md#layout) | — |
| 14–24 | [1. Blocks and rules](../spec/layout.md#1-blocks-and-rules) | [W12](discrepancies.md#w12), [P31](discrepancies.md#p31) |
| 25–74 | [2. Sizes and alignment](../spec/layout.md#2-sizes-and-alignment) | [W12](discrepancies.md#w12), [P31](discrepancies.md#p31) |
| 75–122 | [3. Pools, handles, generations](../spec/layout.md#3-pools-handles-generations) | [W08](discrepancies.md#w08), [L7](discrepancies.md#l7), [W12](discrepancies.md#w12) |
| 123–141 | [4. The layout descriptor](../spec/layout.md#4-the-layout-descriptor) | [W09](discrepancies.md#w09), [W12](discrepancies.md#w12) |
| 142–204 | ↳ [Type records](../spec/layout.md#type-records) | [W09](discrepancies.md#w09), [W12](discrepancies.md#w12) |
| 205–229 | ↳ [Default runs and canonical order](../spec/layout.md#default-runs-and-canonical-order) | [W09](discrepancies.md#w09), [W12](discrepancies.md#w12) |
| 230–250 | [5. Field identity and lineage](../spec/layout.md#5-field-identity-and-lineage) | — |
| 251–272 | [6. The world arena](../spec/layout.md#6-the-world-arena) | [W07](discrepancies.md#w07) |
| 273–281 | [7. Zero initialization and derived migrations](../spec/layout.md#7-zero-initialization-and-derived-migrations) | [W11](discrepancies.md#w11) |
| 282–301 | ↳ [Fields, numbers and collections](../spec/layout.md#fields-numbers-and-collections) | [W11](discrepancies.md#w11) |
| 302–312 | ↳ [Seats and pending questions](../spec/layout.md#seats-and-pending-questions) | [W11](discrepancies.md#w11) |
| 313–334 | ↳ [Optionals, enums and flag sets](../spec/layout.md#optionals-enums-and-flag-sets) | [W11](discrepancies.md#w11) |
| 335–346 | ↳ [Suspended scripts](../spec/layout.md#suspended-scripts) | [W11](discrepancies.md#w11) |
| 347–367 | [8. Restore](../spec/layout.md#8-restore) | [W08](discrepancies.md#w08), [W09](discrepancies.md#w09) |
| 368–386 | [9. The state hash](../spec/layout.md#9-the-state-hash) | [W08](discrepancies.md#w08) |
| 387–447 | [10. Present blocks and snapshot tags](../spec/layout.md#10-present-blocks-and-snapshot-tags) | [P12](discrepancies.md#p12), [P23](discrepancies.md#p23) |

<a id="pir"></a>

## spec/pir.md

[Open the page](../spec/pir.md) · Evidence ledger for [platform](platform-inventory.md) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–7 | [PIR](../spec/pir.md#pir) | — |
| 8–27 | [1. Modules, functions, regions](../spec/pir.md#1-modules-functions-regions) | [P30](discrepancies.md#p30) |
| 28–47 | [2. Types](../spec/pir.md#2-types) | [P30](discrepancies.md#p30) |
| 48–85 | [3. Instructions and the text form](../spec/pir.md#3-instructions-and-the-text-form) | [P30](discrepancies.md#p30) |
| 86–87 | ↳ [Instruction reference](../spec/pir.md#instruction-reference) | [P27](discrepancies.md#p27), [A3](discrepancies.md#a3) |
| 88–108 | ↳ ↳ [Arithmetic and conversions](../spec/pir.md#arithmetic-and-conversions) | [P27](discrepancies.md#p27), [A3](discrepancies.md#a3) |
| 109–129 | ↳ ↳ [Scalar operations and vector reductions](../spec/pir.md#scalar-operations-and-vector-reductions) | [P27](discrepancies.md#p27), [A3](discrepancies.md#a3) |
| 130–153 | ↳ ↳ [Lane operations](../spec/pir.md#lane-operations) | [P27](discrepancies.md#p27), [A3](discrepancies.md#a3) |
| 154–175 | ↳ ↳ [Reshaping and selecting data](../spec/pir.md#reshaping-and-selecting-data) | [P27](discrepancies.md#p27), [A3](discrepancies.md#a3) |
| 176–188 | ↳ ↳ [Shaders and branches](../spec/pir.md#shaders-and-branches) | [P27](discrepancies.md#p27), [A3](discrepancies.md#a3) |
| 189–204 | ↳ [3.1 Loops](../spec/pir.md#31-loops) | — |
| 205–224 | ↳ [3.2 CPU-only forms](../spec/pir.md#32-cpu-only-forms) | — |
| 225–256 | ↳ [3.3 Proved facts](../spec/pir.md#33-proved-facts) | [P29](discrepancies.md#p29) |
| 257–297 | ↳ [3.4 Words that threads share](../spec/pir.md#34-words-that-threads-share) | — |
| 298–319 | ↳ [3.5 Integers of 128 bits, and longer ones](../spec/pir.md#35-integers-of-128-bits-and-longer-ones) | — |
| 320–365 | ↳ [3.6 Steps not every processor has](../spec/pir.md#36-steps-not-every-processor-has) | [L10](discrepancies.md#l10), [P28](discrepancies.md#p28) |
| 366–388 | ↳ [3.7 Callback arguments and captured values](../spec/pir.md#37-callback-arguments-and-captured-values) | — |
| 389–414 | ↳ [3.8 Type parameters](../spec/pir.md#38-type-parameters) | — |
| 415–426 | ↳ [3.9 Steps on several cores](../spec/pir.md#39-steps-on-several-cores) | [P24](discrepancies.md#p24) |
| 427–470 | ↳ [3.10 Byte loops](../spec/pir.md#310-byte-loops) | — |
| 471–499 | ↳ ↳ [ISA 2 vectors and masks](../spec/pir.md#isa-2-vectors-and-masks) | — |
| 500–522 | ↳ [3.11 Recursive functions](../spec/pir.md#311-recursive-functions) | — |
| 523–544 | [4. Effects and the verifier](../spec/pir.md#4-effects-and-the-verifier) | [P28](discrepancies.md#p28), [P29](discrepancies.md#p29), [P30](discrepancies.md#p30) |
| 545–563 | [5. GPU entries, bindings and push blocks](../spec/pir.md#5-gpu-entries-bindings-and-push-blocks) | [P27](discrepancies.md#p27), [P30](discrepancies.md#p30) |
| 564–576 | [6. Lowering to SPIR-V](../spec/pir.md#6-lowering-to-spir-v) | [P27](discrepancies.md#p27) |
| 577–585 | ↳ [Storage buffers](../spec/pir.md#storage-buffers) | [P27](discrepancies.md#p27) |
| 586–597 | ↳ [Floating-point accuracy](../spec/pir.md#floating-point-accuracy) | [P27](discrepancies.md#p27) |

<a id="plan"></a>

## spec/plan.md

[Open the page](../spec/plan.md) · Evidence ledger for [worlds](worlds-inventory.md#plan) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–18 | [Plan](../spec/plan.md#plan) | — |
| 19–26 | [1. Products and their keys](../spec/plan.md#1-products-and-their-keys) | [W13](discrepancies.md#w13) |
| 27–56 | ↳ [Module and code reuse](../spec/plan.md#module-and-code-reuse) | [W13](discrepancies.md#w13) |
| 57–83 | ↳ [Reuse within an image](../spec/plan.md#reuse-within-an-image) | [W13](discrepancies.md#w13) |
| 84–93 | ↳ [Reference pages](../spec/plan.md#reference-pages) | [W13](discrepancies.md#w13) |
| 94–142 | ↳ [Function bodies and interfaces](../spec/plan.md#function-bodies-and-interfaces) | [W13](discrepancies.md#w13) |
| 143–149 | ↳ [Instruction sets](../spec/plan.md#instruction-sets) | [W13](discrepancies.md#w13) |
| 150–187 | [2. The plan's bytes](../spec/plan.md#2-the-plans-bytes) | [W06](discrepancies.md#w06), [W07](discrepancies.md#w07), [W12](discrepancies.md#w12), [W14](discrepancies.md#w14), [P11](discrepancies.md#p11) |
| 188–243 | ↳ [The sim section, in order](../spec/plan.md#the-sim-section-in-order) | [W06](discrepancies.md#w06), [W07](discrepancies.md#w07), [W12](discrepancies.md#w12), [W14](discrepancies.md#w14), [P11](discrepancies.md#p11) |
| 244–254 | ↳ [The present and budget sections](../spec/plan.md#the-present-and-budget-sections) | [W06](discrepancies.md#w06), [W07](discrepancies.md#w07), [W12](discrepancies.md#w12), [W14](discrepancies.md#w14), [P11](discrepancies.md#p11) |
| 255–288 | [3. Arena layout and instance access](../spec/plan.md#3-arena-layout-and-instance-access) | [W07](discrepancies.md#w07) |
| 289–312 | [4. One tick, in order](../spec/plan.md#4-one-tick-in-order) | [W04 / L1](discrepancies.md#w04), [W05](discrepancies.md#w05), [W10](discrepancies.md#w10) |
| 313–345 | ↳ [Functions inside of others](../spec/plan.md#functions-inside-of-others) | — |
| 346–376 | ↳ [Loops on several cores](../spec/plan.md#loops-on-several-cores) | — |
| 377–398 | ↳ [A tick that fails](../spec/plan.md#a-tick-that-fails) | [W10](discrepancies.md#w10) |
| 399–405 | [5. Present fields](../spec/plan.md#5-present-fields) | [P11](discrepancies.md#p11), [P12](discrepancies.md#p12) |
| 406–472 | [6. Migration programs](../spec/plan.md#6-migration-programs) | [W10](discrepancies.md#w10), [W11](discrepancies.md#w11), [R4](discrepancies.md#r4) |
| 473–475 | [7. Composition errors](../spec/plan.md#7-composition-errors) | [W12](discrepancies.md#w12), [W14](discrepancies.md#w14) |

<a id="release"></a>

## spec/release.md

[Open the page](../spec/release.md) · Evidence ledger for [reference](reference-inventory.md#releasemd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–18 | [Release](../spec/release.md#release) | — |
| 19–41 | [0. Signatures and names](../spec/release.md#0-signatures-and-names) | — |
| 42–68 | [1. The manifest](../spec/release.md#1-the-manifest) | [R4](discrepancies.md#r4) |
| 69–91 | [2. The signer certificate](../spec/release.md#2-the-signer-certificate) | [R3](discrepancies.md#r3) |
| 92–118 | [3. Accepting a head](../spec/release.md#3-accepting-a-head) | [R4](discrepancies.md#r4) |
| 119–125 | [4. The install record and the selector](../spec/release.md#4-the-install-record-and-the-selector) | [W04 / L1](discrepancies.md#w04), [R1](discrepancies.md#r1), [R2](discrepancies.md#r2) |
| 126–153 | ↳ [Install record](../spec/release.md#install-record) | [W04 / L1](discrepancies.md#w04), [R1](discrepancies.md#r1), [R2](discrepancies.md#r2) |
| 154–182 | ↳ [World index](../spec/release.md#world-index) | [W04 / L1](discrepancies.md#w04), [R1](discrepancies.md#r1), [R2](discrepancies.md#r2) |
| 183–194 | ↳ [Save round](../spec/release.md#save-round) | [W04 / L1](discrepancies.md#w04), [R1](discrepancies.md#r1), [R2](discrepancies.md#r2) |
| 195–206 | ↳ [Choosing a copy](../spec/release.md#choosing-a-copy) | [W04 / L1](discrepancies.md#w04), [R1](discrepancies.md#r1), [R2](discrepancies.md#r2) |
| 207–224 | ↳ [Retaining and repairing objects](../spec/release.md#retaining-and-repairing-objects) | [R4](discrepancies.md#r4) |
| 225–244 | ↳ [Storage and locking requirements](../spec/release.md#storage-and-locking-requirements) | [R1](discrepancies.md#r1), [R2](discrepancies.md#r2) |
| 245–273 | ↳ [Replacing the record](../spec/release.md#replacing-the-record) | [R1](discrepancies.md#r1), [R2](discrepancies.md#r2) |
| 274–284 | ↳ [Player messages and log rotation](../spec/release.md#player-messages-and-log-rotation) | [P38](discrepancies.md#p38) |
| 285–301 | ↳ [Installed worlds and replays](../spec/release.md#installed-worlds-and-replays) | [R1](discrepancies.md#r1), [R2](discrepancies.md#r2), [W25](discrepancies.md#w25) |
| 302–324 | ↳ ↳ [Periodic saves](../spec/release.md#periodic-saves) | [R1](discrepancies.md#r1), [R2](discrepancies.md#r2), [W25](discrepancies.md#w25) |
| 325–343 | ↳ ↳ [Recovery and cleanup](../spec/release.md#recovery-and-cleanup) | [R1](discrepancies.md#r1), [R2](discrepancies.md#r2), [W25](discrepancies.md#w25) |
| 344–366 | ↳ ↳ [Shutdown and checkpoint selection](../spec/release.md#shutdown-and-checkpoint-selection) | [R1](discrepancies.md#r1), [R2](discrepancies.md#r2), [W25](discrepancies.md#w25) |
| 367–377 | ↳ ↳ [Replay](../spec/release.md#replay) | [W04 / L1](discrepancies.md#w04), [W26](discrepancies.md#w26), [W15](discrepancies.md#w15) |
| 378–388 | ↳ [Selection and trial](../spec/release.md#selection-and-trial) | [R3](discrepancies.md#r3) |
| 389–399 | ↳ ↳ [Choose the program](../spec/release.md#choose-the-program) | [R3](discrepancies.md#r3) |
| 400–409 | ↳ ↳ [Track attempts](../spec/release.md#track-attempts) | [R3](discrepancies.md#r3) |
| 410–422 | ↳ ↳ [Promote a trial](../spec/release.md#promote-a-trial) | [R3](discrepancies.md#r3) |
| 423–451 | [5. The stub's own update and Windows signing](../spec/release.md#5-the-stubs-own-update-and-windows-signing) | [R3](discrepancies.md#r3), [R4](discrepancies.md#r4) |

<a id="syntax"></a>

## spec/syntax.md

[Open the page](../spec/syntax.md) · Evidence ledger for [language](language-inventory.md#specsyntaxmd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–12 | [Puck in one page](../spec/syntax.md#puck-in-one-page) | — |
| 13–83 | [A module](../spec/syntax.md#a-module) | — |
| 84–112 | [Common syntax](../spec/syntax.md#common-syntax) | [L2](discrepancies.md#l2) |
| 113–138 | [Range checks and failure](../spec/syntax.md#range-checks-and-failure) | — |
| 139–158 | [Values, storage and simulation](../spec/syntax.md#values-storage-and-simulation) | [L2](discrepancies.md#l2) |

<a id="vectors-readme"></a>

## spec/vectors/README.md

[Open the page](../spec/vectors/README.md) · Evidence ledger for [reference](reference-inventory.md#read-only-files-and-vectorsreadmemd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–7 | [Reference data](../spec/vectors/README.md#reference-data) | — |
| 8–21 | [Data used by examples](../spec/vectors/README.md#data-used-by-examples) | [D4](discrepancies.md#d4) |
| 22–31 | [Simulation and performance records](../spec/vectors/README.md#simulation-and-performance-records) | [D5](discrepancies.md#d5), [D6](discrepancies.md#d6), [D7](discrepancies.md#d7), [W17](discrepancies.md#w17) |
| 32–47 | [Workloads](../spec/vectors/README.md#workloads) | [D7](discrepancies.md#d7), [L13](discrepancies.md#l13), [W03](discrepancies.md#w03) |

<a id="web"></a>

## spec/web.md

[Open the page](../spec/web.md) · Evidence ledger for [platform](platform-inventory.md) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–15 | [Web](../spec/web.md#web) | — |
| 16–43 | [1. Serving a browser build](../spec/web.md#1-serving-a-browser-build) | [P15](discrepancies.md#p15), [P21](discrepancies.md#p21) |
| 44–58 | ↳ [Select a world and runtime options](../spec/web.md#select-a-world-and-runtime-options) | [P15](discrepancies.md#p15), [P21](discrepancies.md#p21) |
| 59–82 | [2. Memory](../spec/web.md#2-memory) | — |
| 83–93 | ↳ [Account for both stacks](../spec/web.md#account-for-both-stacks) | — |
| 94–114 | [3. Threads](../spec/web.md#3-threads) | [P16](discrepancies.md#p16), [P24](discrepancies.md#p24) |
| 115–142 | [4. Modules](../spec/web.md#4-modules) | [P17](discrepancies.md#p17) |
| 143–159 | ↳ [The `puck` custom section](../spec/web.md#the-puck-custom-section) | [P17](discrepancies.md#p17) |
| 160–183 | ↳ [Select and test an image](../spec/web.md#select-and-test-an-image) | [P17](discrepancies.md#p17) |
| 184–190 | [5. Browser host functions](../spec/web.md#5-browser-host-functions) | [P16](discrepancies.md#p16), [P25](discrepancies.md#p25) |
| 191–200 | ↳ [Output, memory and environment](../spec/web.md#output-memory-and-environment) | [P25](discrepancies.md#p25) |
| 201–214 | ↳ [Scheduling and execution](../spec/web.md#scheduling-and-execution) | [P16](discrepancies.md#p16), [P24](discrepancies.md#p24) |
| 215–225 | ↳ [Devices and datagrams](../spec/web.md#devices-and-datagrams) | [P21](discrepancies.md#p21) |
| 226–241 | ↳ [Files and directories](../spec/web.md#files-and-directories) | [P25](discrepancies.md#p25) |
| 242–282 | [6. The picture](../spec/web.md#6-the-picture) | [P18](discrepancies.md#p18), [P23](discrepancies.md#p23), [W06](discrepancies.md#w06) |
| 283–320 | [7. Input](../spec/web.md#7-input) | [P19](discrepancies.md#p19), [P20](discrepancies.md#p20), [W23](discrepancies.md#w23), [W24](discrepancies.md#w24) |
| 321–327 | [8. Sound](../spec/web.md#8-sound) | — |
| 328–336 | [9. Player-supplied data](../spec/web.md#9-player-supplied-data) | [P26](discrepancies.md#p26), [W04 / L1](discrepancies.md#w04) |
| 337–365 | [10. Datagrams](../spec/web.md#10-datagrams) | [P21](discrepancies.md#p21), [W21](discrepancies.md#w21) |
| 366–378 | [11. Local storage and saves](../spec/web.md#11-local-storage-and-saves) | [P15](discrepancies.md#p15), [P22](discrepancies.md#p22), [W24](discrepancies.md#w24) |
| 379–391 | [12. Browsers](../spec/web.md#12-browsers) | — |

<a id="words"></a>

## spec/words.md

[Open the page](../spec/words.md) · Evidence ledger for [reference](reference-inventory.md#readmemd-authormd-and-wordsmd) · [File index](inventory.md#files)

| Lines | Section reviewed | Open or related findings |
|---:|---|---|
| 1–2 | [Messages and comments](../spec/words.md#messages-and-comments) | — |
| 3–9 | [Messages](../spec/words.md#messages) | — |
| 10–28 | ↳ [Compiler diagnostics](../spec/words.md#compiler-diagnostics) | [D2](discrepancies.md#d2) |
| 29–45 | ↳ [Classify an edit](../spec/words.md#classify-an-edit) | — |
| 46–58 | [Comments](../spec/words.md#comments) | [D3](discrepancies.md#d3) |
