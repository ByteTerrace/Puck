# Standard library index (`experimental/vNext/src/std/`)

The modules under `experimental/vNext/src/std/`. Write `import Name` and `puckc` loads the module and its imports automatically (`experimental/vNext/src/std/README.md`). Run `puckc reference experimental/vNext/src/std` or `puckc ask Name.fn` for full signatures and examples.

## 1. By need

### Integers, division, and bits

| Module | Exports | Use for |
|---|---|---|
| `integers.puck` | `ceil_divide`, `floor_divide`, `nearest_divide`, `floor_modulo`, `align_down`, `align_up`, `gcd`, `lcm`, `inverse_mod_power_of_two` | Rounding division, floored modulo, alignment, Stein GCD/LCM, odd modular inverse (`where T in integer`/`unsigned`/`signed`). |
| `bits.puck` | `alternating_mask`, `every_third_mask`, `spread2`, `gather2`, `spread3`, `gather3`, `has_lower_top_bit`, `prefix_xor`, `low_mask`, `bit_length`, `lowest_bit`, `ceil_power_of_two`, `reverse` | Bit masks, carryless Morton interleave/deinterleave, span fill, bit length, lowest set bit, power-of-two rounding. |
| `primes.puck` | `is_prime`, `next_prime`, `previous_prime`, `nth`, `root_fraction`, `prime_factor` | Deterministic 64-bit primality test, prime lookup/generation, factorization. |
| `bigintegers.puck` (`BigIntegers`) | `most_words`, `significant`, `bits`, `compare`, `set`, `add`, `subtract`, `multiply`, `multiply_add`, `divide_word`, `divide`, `shift_left`, `shift_right`, `read_decimal`, `write_decimal` | Unsigned integers of up to 16,384 bits as views of 64-bit words, lowest first. Each function writes its answer into room the caller gives and says whether it fitted; nothing allocates. |
| `wholes.puck` (`Wholes`) | `Pool`, `Whole`, `number`, `value`, `negated`, `compare`, `smaller`, `larger`, `add`, `subtract`, `multiply`, `divide`, `common_divisor`, `power_of_two`, `bits`, `keep` | Whole numbers of any size and either sign as values of 8 bytes, whose words lie in one pool. An answer without room is 0 and sets `Pool.full`, so that a calculation asks once at its end. `bigintegers.puck` is under it. |
| `bitgrids.puck` (`BitGrids`) | `reach_straight`, `reach_diagonal`, `reach_straight_from_all`, `reach_diagonal_from_all` | The cells of an 8×8 grid held as a `u64` that are reached along straight lines until the first one that is taken, from one cell (tables) or from many at once (fills). |

### Vectors, angles, rotations, and rigid frames

| Module | Exports | Use for |
|---|---|---|
| `vectors.puck` | `dot`, `cross`, `cross3`, `magnitude`, `distance`, `within_distance`, `unit`, `mix`, `rebound` | 1–4 lane fixed-point and `float32` shader vector math; `within_distance` avoids `sqrt`. |
| `angles.puck` | `pi`, `pi_bits`, `sin`, `cos`, `sincos`, `sincos_half`, `from_vector` | Turns in `unit64` (exact quarter turns, < 2 steps error) with `float32` shader overloads. |
| `headings.puck` | `from_angle`, `inverse`, `compose`, `rotate_vector`, `from_to` | 2D unit directions as `(cos, sin)`. |
| `rotations.puck` | `from_axis_angle`, `inverse`, `compose`, `rotate_vector`, `from_to` | 3D right-handed `unit64x4` quaternions (with `float32` shader overloads). Keep inputs unit length (`Vectors.unit`). |
| `transforms.puck` | `Transform`, `point_to_parent`, `point_to_local`, `direction_to_parent`, `direction_to_local`, `compose`, `inverse`, `mix` | 3D rigid local coordinate frames (translation + quaternion). |

### Geometry, collision, and spatial keys

| Module | Exports | Use for |
|---|---|---|
| `boxes.puck` | `Box`, `Span`, `around`, `is_empty`, `overlap`, `intersection`, `contains`, `contains_box`, `union`, `expanded`, `clip_segment`, `clip_segment3`, `closest_point`, `Exit`, `shortest_exit` | 2D/3D axis-aligned boxes (`Box(2)`, `Box(3)`), segment-box clip, nearest point, way out. |
| `segments.puck` | `ClosestPoints`, `closest_to_box`, `closest_points`, `closest_to_cylinder`, `shortest_exit_from_box` | Exact closest points of a segment and a box, a cylinder or a segment, rounded once per lane; a segment's way out of a box by six axes. |
| `cylinders.puck` | `project_to_circle`, `closest_point`, `shortest_exit` | Exact closest point and way out of an upright cylinder; `project_to_circle` carries a point onto a circle, rounded once. |
| `sweeps.puck` | `Cylinder`, `Capsule`, `Solid`, `Hit`, `SweepResult`, `clear_fraction`, `sweep`, `sweep_moving` | A sphere or capsule swept along a straight move against a box, cylinder or capsule that stands still or moves too. |
| `broadphase.puck` (`BroadPhase`) | `BoundingSphere`, `Grid`, `Pair`, `PairResult`, `build`, `pairs`, `query` | A sorted-sweep broad phase over bounding spheres: pairs under a budget and a box's spheres, built again from the last order. |
| `spatialgrid.puck` (`SpatialGrid`) | `Point`, `CellEntry`, `Cell`, `Neighbor`, `finest`, `widest`, `max_points`, `rebuild`, `query`, `for_each_nearest`, `stress`, `stress_placed`, `stress_cells` | Uniform cells for bounded local perception: `query` samples the 27 neighboring cells under an inspection budget and keeps the nearest points. |
| `flocks.puck` | `Neighbor`, `Weights`, `Steering`, `Flight`, `normalize_or_zero`, `project_direction`, `coincident_separation`, `clamp_length`, `blend`, `evaluate`, `step` | Flock steering over a bounded snapshot of neighbors: separation, alignment and cohesion blended with a goal. |
| `powers.puck` | `log2`, `exp2`, `pow` | Base-2 logarithms of `unit64` values in steps of 2^-56, and powers. |
| `supports.puck` | `Cylinder`, `Superellipsoid`, `Core`, `support` | The farthest point of a point, box, rod, cylinder or superellipsoid core along a way. |
| `contacts.puck` | `Solid`, `Gap`, `gap` | GJK and EPA: the gap or depth of two placed, rounded convex solids, with exact steering predicates. |
| `morton.puck` | `encode2`, `decode2`, `encode3`, `decode3`, `is_less2`, `is_less3`, `level2`, `level3`, `next_in_box2`, `next_in_box3` | 2D/3D Morton keys, range stepping, and spatial cell order. |

### Motion, ticks, randomness, and noise

| Module | Exports | Use for |
|---|---|---|
| `rates.puck` | `Rate`, `Rate2`, `Rate3`, `AngularRate`, `step`, `step2`, `step3`, `step_angle` | Drift-free per-second motion across fixed ticks (keeps sub-step remainder). |
| `springs.puck` | `Spring`, `follow` | Closed-form damped springs over 1–3 lanes. |
| `chance.puck` | `philox`, `below`, `below_large`, `uniform`, `bernoulli`, `shuffle` | Scaling a uniform draw (`next_random(sea)` or `random_at(sea, j)` from a `random` source), the Philox4x32-10 block, and a random order of any view. |
| `noise.puck` | `value_and_gradient`, `value`, `value_and_gradient3`, `value3` | Smooth 2D/3D value noise; ticks and shaders agree at corners. |

### Views, sorting, text, and raw bytes

| Module | Exports | Use for |
|---|---|---|
| `views.puck` | `find`, `find_index`, `partition_point`, `min_where`, `reverse`; `most`, `copy`, `clear`, `equal`, `is_less`, `is_zero` | Questions over a view of any type, by a block (`predicate = (it) { ... }`, `less = (a, b) { ... }`), and bounds-checked byte view ops (`[u8]` / `&[u8]`), safe downward overlap on `copy`. |
| `sorts.puck` | `sort_by_key`, `max_length_without_scratch`, `sort_with_scratch`, `sort` | Stable ascending sort of parallel `u64` keys and `u32` ids. `sort` puts up to 4,096 things of any type in the order of a block, `less = (a, b) { ... }`; `sort_with_scratch` takes more, with room from the caller. |
| `lists.puck` | `List(T)`, `push`, `pop`, `get`, `set`, `used`, `push_all`, `remove`, `swap_remove`, `remove_where`, `insert`, `clear`, `move_into` | A list that grows in memory that its owner gives (`nodes.items = stack([Node; 4096])`): `push` returns `false` when it is full, and `move_into` takes it to more memory. It holds a view, so it lies outside the state. |
| `maps.puck` | `Map(K, V)`, `Entry`, `used`, `count`, `contains`, `get`, `place_of`, `put`, `update`, `find_or_put`, `remove`, `swap_remove`, `remove_where`, `clear` | A map from any keys to any values. `used` shows the entries without gaps, in the order in which the keys came: `for entry in prices.used()`. `update` changes a value in one search: `update(into = &counts, key = word, first = 0, next = (n) { sat(n + 1) })`. `remove` keeps the order and moves what follows, `swap_remove` puts the last entry in the gap, and `remove_where` is for many at a time. Its memory comes from the owner; it lies outside the state. |
| `sets.puck` | `Set(K)`, `used`, `count`, `contains`, `place_of`, `add`, `remove`, `swap_remove`, `remove_where`, `clear` | Each key once, in the order in which they came: a map without values. `add` returns whether the key is new, or `none` if the set is full. |
| `indexes.puck` | `Index`, `most`, `capacity`, `find`, `find_text`, `find_or_insert`, `find_or_insert_text`, `insert`, `remove`, `renumber`, `close_gap`, `move_down`, `clear`, `move_into` | Numbers for keys that lie elsewhere, such as texts: `find_or_insert` returns the number of a known one or puts in the next, and a block `same = (n) { ... }` compares. `find_or_insert_text` hashes a text itself; for other keys a block takes the seed, `hash = (seed) { hash(key, seed) }`. The slots come from the owner, a power of two of `u64`, full at three quarters. |
| `queues.puck` | `capacity`, `Queue(T)`, `push`, `pop`, `get`, `clear` | Up to 32 things of one type that wait, in state. A place that becomes free holds again what it held at first. |
| `rings.puck` | `Ring(T)`, `first`, `second`, `first_free`, `second_free`, `extend`, `get`, `push`, `push_latest`, `push_all`, `pop`, `pop_into`, `drop_first`, `clear`, `move_into` | A ring buffer of any size in memory that its owner gives, outside the state. `push` refuses when it is full, and `push_latest` drops the oldest and returns it. `first` and `second` are the elements in order, `first_free` and `second_free` the places to fill before `extend`. |
| `statemachines.puck` | `reject`, `Width`, `states_of`, `plain_shift`, `pack_symbol`, `fits`, `mask_of`, `state_of`, `run`, `run_four` | State machines of at most 64 states that take a step in one load and one shift. |
| `statepacking.puck` | `Outcome`, `find_shifts` | The long search for shifts under which a state machine fits in words of 32 or 64 bits. Run it once and write the shifts down. |
| `utf8.puck` | `valid`, `fault`, `decode`, `encode`, `count`, `past_ascii`, `step`, `whole`, `begun`, `rejected` | Whether bytes are well-formed UTF-8, where they stop being so, how many scalars they hold, and one scalar read or written. |
| `utf16.puck` | `from_utf8`, `to_utf8` | Text for Windows and back. Ill-formed text is refused both ways. |
| `reader.puck` | `Cursor`, `open`, `take`, `skip`, `byte`, `half`, `word`, `long`, `string`, `skip_string`, `entries` | Little-endian reads in order; `Cursor.cut` says once whether the input was too short. |
| `measures.puck` | `Extent`, `width`, `vector`, `array`, `place`, `closed`, `tagged`, `pool` | Sizes, alignments and places of the types in a layout. For the compiler and the node. |
| `layouts.puck` | `Layout`, `Kind`, `Fault`, `Wrong`, `Walk`, `room`, `open`, `defaults`, `holds`, `mistake`, `way`, `forget`, `kept`, `renew` | Opens the description of a state, writes its default bytes, and says what is wrong with bytes from outside, where, and in which member. For the compiler and the node. |
| `programs.puck` | `Act`, `Op`, `every`, `next`, `writes`, `take_program`, `cuts`, `reads`, `run` | Reads and runs the program that carries a saved state over to a new layout. For the compiler and the node. |
| `texts.puck` | `Cursor`, `Writer`, `read_until`, `consume_prefix`, `read_bytes`, `read_u32`, `parse_u64`, `write`, `write_low_bytes`, `write_u64`, `write_fixed64`, `parse_fixed64`, `write_hex`, `written` | Bounds-checked text parsing and formatting into byte views. |
| `bytes.puck` | `copy`, `fill`, `equal`, `is_zero`, `compare`, `c_string_length`, `append_c_string`, `decode_hex`, `write_decimal`, `borrow_c_string` | **Raw-pointer unchecked ops** (raw node/stub code only; prefer `Views` and `Texts` where lengths are known). |

### Memory: arenas, heaps, and what grows

| Module | Exports | Use for |
|---|---|---|
| `memory.puck` | `Source`, `aligned` | What gives memory. `room([T; count], &source)` takes a zeroed view from any source, or `none`; a third argument makes an earlier view longer. |
| `arenas.puck` | `Arena`, `open`, `over`, `is_open`, `take`, `resize`, `mark`, `reset`, `close`, `in_use`, `held`, `kept` | Memory that dies together: taking moves one mark, `reset` or `close` frees all at once. The first choice. |
| `heaps.puck` | `Heap`, `open`, `take`, `resize`, `free`, `trim`, `close`, `held`, `largest`, `kept` | Memory taken and given back block by block, in any order and from any core. |
| `buffers.puck` | `Buffer`, `over`, `take`, `resize` | A `stack` array that goes on in another source: what is short stays on the stack, and what outgrows it moves to a heap or an arena. |
| `growable.puck` | `reserve`, `push`, `push_all`, `insert`; `reserve_ring`, `push_ring`; `put`, `update`, `find_or_put`; `add`; `reserve_numbers`, `put_number`, `find_or_insert` | Growable lists, rings, maps, sets and indexes: they take more capacity from a source of memory when they are full. Each must start empty or in memory of that source, never in a `stack` array. |
| `pages.puck` | `System`, `windows`, `linux`, `reserve`, `commit`, `decommit`, `release`, `whole`, `page`, `step`, `most` | Pages of the system, under arenas and heaps. Seldom needed directly. |

### Hashing and cryptography

| Module | Exports | Use for |
|---|---|---|
| `hashes.puck` | `begin`, `mix`, `of_text` | The one hash by which tables find their keys, which the built-in `hash` calls for values. Not for files, states or proofs. |
| `lattices.puck` | `hash2`, `hash3` | The same number for the same seed and point of a 2D or 3D grid, in up to four lanes. |
| `trials.puck` | `splitmix64`, `fnv`, `fnv_start` | Numbers to make test cases from, and one number that stands for all results of a test. |
| `elfhashes.puck` | `hash_of` | The hash of names that ELF prescribes. |
| `xxh3.puck` | `Accumulators`, `Hasher`, `hash`, `begin`, `update`, `finish` | XXH3-128 for trusted inputs (state hashes). |
| `fingerprints.puck` | `page`, `pages`, `page_of`, `begin`, `state` | The fingerprint of a world's state from the digests of its pages. For the compiler and the node. |
| `sha256.puck` | `Hasher`, `compress`, `compress_software`, `compress_sha_ni`, `begin`, `update`, `finish`, `hash` | FIPS 180-4 SHA-256 with runtime SHA-instruction dispatch. |
| `sha384.puck` | `Hasher`, `begin`, `update`, `finish`, `hash` | SHA-384 for public inputs only (not constant-time). |
| `p384.puck` | `Signature`, `on_curve`, `check_signature`, `verify` | ECDSA P-384 verification for public data only (variable time). |

### Worlds, seats, and node runtime

| Module | Exports | Use for |
|---|---|---|
| `gamepads.puck` | `Gamepad` | Standard gamepad seat record (`left_stick`, `buttons`). |
| `populations.puck` | `allocate`, `is_live`, `free`, `clear`, `snapshot_ids`, `count` | Which places of a population are taken. The language calls these for a `[T; ..=N]` field; an author has no need of them. |
| `identities.puck` | `Identity`, `Checkpoint`, `tick_switches`, `tick_failed`, `RecordingHeader`, `world_id`, `matches_world_id`, `family`, `is_less`, `init_checkpoint`, `init_recording`, `is_checkpoint`, `is_recording`, `is_recording_of` | World IDs, checkpoint headers, and recording headers (`experimental/vNext/spec/input.md`). |
| `boots.puck` | `version`, `recording`, `following`, `Boot`, `Entry`, `Scheduled`, `entries`, `switches`, `switches_of`, `is_valid`, `record`, `follow` | `raw module`: boot record parsing and validation (`experimental/vNext/spec/abi.md` §1). |
| `presentslots.puck` (`PresentSlots`) | `Region`, `Slot`, `half`, `region_bytes`, `previous_state`, `both_states`, `current_state`, `try_acquire_write_slot`, `publish`, `try_pin_slot`, `pin_latest`, `unpin` | `raw module`: triple-slot tick-to-frame handoff (`experimental/vNext/spec/layout.md` §10). |
| `cpu.puck` | `Features`, `features`, `isa_level`, `force_baseline`, `isa_level_from_cpuid`, `missing_baseline_feature`, `physical_cores` | `raw module`: cached `cpuid`/`xcr0` feature checks and the instruction-set level. |

## 2. Copy by language pattern

| Pattern you need | Example to read |
|---|---|
| Generic numeric functions (`where T in integer`, `unsigned`, `signed`) | `experimental/vNext/src/std/maths/integers.puck` (`ceil_divide`, `floor_modulo`, `align_up`) |
| Lane-generic struct and functions (`where N in 2..=3`) | `experimental/vNext/src/std/physics/boxes.puck` (`Box`, `around`, `overlap`, `closest_point`) |
| Dual fixed-point + `float32` shader overloads | `experimental/vNext/src/std/maths/vectors.puck` (`unit`), `experimental/vNext/src/std/maths/rotations.puck` (`from_axis_angle`, `compose`, `rotate_vector`) |
| Compile-time lookup table (`[for k in 0..N { ... }]`) | `experimental/vNext/src/std/maths/angles.puck` (`arc`, `slope`), `experimental/vNext/src/std/maths/bits.puck` (`halves`, `thirds`) |
| A table of texts and a lookup by `==` on views | `experimental/vNext/cases/words.puck` (`keywords`, `find`) |
| A constant made of another, and what `puckc ask` says of it | `experimental/vNext/cases/aliases.puck` (`stub_block`, `in_page`) |
| A phase of a script that a condition or a time ends (`until`) | `experimental/vNext/cases/until.puck` (`cast`, `hurried`, `patrol`) |
| One answer from a loop (`count`, `sum`, `any`, `all`, `min`, `max`) | `experimental/vNext/cases/shore.puck` |
| A loop and a query over the elements of an array, a view or a table of numbers | `experimental/vNext/cases/walks.puck` (`shallowest`, `passable`, `deepest`, `deeper`) |
| A missing answer chosen in one line, `none` on one side of `if ... then ... else` | `experimental/vNext/cases/arms.puck` (`digit`, `larger`) |
| A script for each member of a population in a struct, also by the member's name | `experimental/vNext/cases/crews.puck` (`heal`), `experimental/vNext/cases/herds.puck` (`roam`) |
| What a state says of its fields (`state { ... } where ...`) | `experimental/vNext/cases/vault.puck` (`lock`, `settle`) |
| A constant worked out from a table or a block | `experimental/vNext/cases/given.puck` (`all`, `even`) |
| Exact `i128` solve with raw conversion (`raw`/`from_raw`) | `experimental/vNext/src/std/physics/segments.puck` (`closest_to_box`, `lane`) |
| Strong `property` with symmetry + convexity checks | `experimental/vNext/src/std/physics/segments.puck` (`closest_to_box`), `experimental/vNext/src/std/physics/boxes.puck` (`clip_segment`, `intersection`) |
| `property` checking the `none` branch via `else { return ... }` | `experimental/vNext/src/std/maths/integers.puck` (`align_up`, `lcm`), `experimental/vNext/src/std/maths/vectors.puck` (`unit`) |
| `workload` block with `Gallery model, not recorded` | `experimental/vNext/src/std/physics/boxes.puck` (`is_empty`, `overlap`, `clip_segment3`) |
| `workload` block matching recorded world lengths | `experimental/vNext/src/std/memory/views.puck` (`copy`), `experimental/vNext/src/std/maths/integers.puck` (`align_down`) |
| `u64x4` SIMD loop on byte/integer views | `experimental/vNext/src/std/memory/views.puck` (`long_copy`, `clear`), `experimental/vNext/src/std/collections/sorts.puck` (`deciding`) |
| `raw module` with `cell` cache and `cpuid`/`xcr0` | `experimental/vNext/src/std/cpu.puck` |
| Minimal world (`state`, `tick`, `pass`, `example`, owner input) | `experimental/vNext/spec/author.md` (ferry & meadow), `experimental/vNext/worlds/shoal/shoal.puck`, `experimental/vNext/worlds/marks/marks.puck` |
