# Standard modules

`import Vectors`, or just `Vectors.` in the code, resolves by module name anywhere under `src/std`.
Folders group related sources. Name files after their modules.

Keep calls of the host and the OS outside this tree: [`src/system`](../system/README.md) has files, arguments and output.
Its `Startup.open_memory`, and `Os.open_memory` of [the host](../host/win/os.puck), supply system function addresses to
[Pages](memory/pages.puck).
Pass a [memory source](../../spec/lang.md#memory-from-a-source) to code
that needs to grow. Its owner controls the allocation lifetime.

[Contracts](contracts/) say what two programs hand each other, such as the host and
the node, or the compiler and the node: both sides take it from there. Such are the
[table of the host](contracts/hosttables.puck), [what a tick gets](contracts/tickenvs.puck), the
[digests of a plan](contracts/plandigests.puck), the [draw words](contracts/origins.puck), what a
[frame program](contracts/frameprograms.puck) is and the [head of a module](contracts/moduleheads.puck) of WebAssembly.
A program that stops itself is [told with these words](contracts/stopwords.puck), and what a run says of its worlds as data
is [a record](contracts/runrecords.puck).
A plan has its [bytes](contracts/blueprints.puck), the [bytes of the code table](contracts/codetables.puck) of each of the
[processors](contracts/processors.puck), its [layouts](contracts/layouts.puck) with the
[sizes in them](contracts/measures.puck), and the [migrations](contracts/migrations.puck) from another one. A run has the
[boot record](contracts/boots.puck), the [identity](contracts/identities.puck) of a world, the
[fingerprint](contracts/fingerprints.puck) of its state and the [buffers](contracts/presentbuffers.puck) of what
it shows. The [console](contracts/consoles.puck) has its steps and outcomes, and its
[messages](contracts/consolewires.puck) on the way. A release goes out by the
[name of a channel](contracts/channelnames.puck).

Use [P384](crypto/p384.puck) only on public data. Its operations take variable time.
What takes a secret key goes to the library of the system by [Surroundings](net/surroundings.puck): AES-GCM, and
agreement and signatures with P-256. On top of that stand [HKDF](crypto/hkdf.puck), [HPKE](crypto/hpke.puck) and
[groups that share keys](crypto/mls/mlsgroups.puck) (Messaging Layer Security, RFC 9420).

[Mixes](sounds/mixes.puck) makes what is heard of the sound of a world and of voices, and
[SoundRings](sounds/soundrings.puck) brings the samples of a world from its clock and rate to those of a sound card.
For a world that makes its sounds itself, [Synths](sounds/synths.puck) has waves in whole numbers.

[Voice](voice/) has what a room of friends is made of ([contract](../../spec/voice.md)): [Opus](voice/opus/opusdecoder.puck),
the [sound of a room](voice/sounds/voicetalks.puck) with echo and noise taken out, a [circle](voice/circles/circles.puck) and its
[host](voice/circles/relays.puck), and [Nearby](voice/nearby.puck) for a world in which friends hear each other by where
they stand. [Faces](faces/) is for a program that paints itself ([contract](../../spec/presenter.md)).

[Aes](crypto/aes.puck) keeps messages secret and shows whether anybody changed one: `begin` a key, `seal`, `open` and
`wipe`. A key and a message that is not sealed are `secret` by their types, and what is sealed is public. No nonce may
come twice, and a tick can, so take none there: the checker refuses these calls in a tick, since they work with the
instructions that a processor has for the cipher. [Its head](crypto/aes.puck) says where to take nonces from.

[Hmac](crypto/hmac.puck) shows that a message is from somebody with the same key and that nobody changed it: `mac` for a
whole one, `mac_revealed` for a signature that is sent, or `begin`, `update` and `finish` for pieces. A key is
`[secret u8]`, and so is a MAC until somebody says `reveal`: the compiler holds the code to a time that says nothing of
either, and erases what a frame held of them. Compare a MAC that somebody sent with `same` of
[Secrets](net/secrets.puck), or as secrets with `==`.

A digest of secret bytes is a secret too: `hash_secret` of [Sha256](hashing/sha256.puck) and of
[Sha1](hashing/sha1.puck), with `Sha256.Hasher(secret u8)` and its `update_secret` and `finish_secret` for pieces, and
`hash` of [Sha384](hashing/sha384.puck), which takes bytes of either kind. `Views.copy` copies secret bytes, and
`Views.equal_secret` compares them.

Which of two neighbours to take:

- The language finds, counts, sums and compares in a view, and fills an array with `all = 0`.
  [Views](memory/views.puck) does what goes beyond that: `copy`, `clear`, `is_zero` and `is_less` for bytes,
  `read_number` and `write_number` for a number of a width that is known only as the program runs, and with `big` in
  their names for the highest byte first. For elements of any type it has `copy_items`, `copy_within`, `fill`,
  `count_up`, `replace`, `reverse`, `rotate` and `drop_repeats`, and for sorted ones `partition_point` and
  `equal_range`. `partition_of` searches places that lie in no view, and `last_position`, `greatest_position` and
  `least_position` give a place that no query gives. A `copy`, `copy_items` or `copy_within` that is not known to fit
  needs an `else`. [Bytes](memory/bytes.puck) takes pointers in `unsafe` code, with counts that nothing checks.
- `push_all` of [Lists](collections/lists.puck) to put views one behind the other, and `copy` of
  [Supplies](collections/supplies.puck) for a copy in new memory.
- [Supplies](collections/supplies.puck) also for what goes into a list that grows: an element only if it is not there
  (`push_new`, `place_of`), several views or joined words (`push_parts`, `push_joined`), one element many times
  (`push_repeated`, `extend_with`), and a number by its bytes from either end or a length in front of bytes
  (`push_each_bytes`, `push_big_number`, `push_counted`). It makes the joined, replaced, small-lettered, Base64 and
  SHA-256 forms of a text in new memory. `push_new` of [Lists](collections/lists.puck) is for a list that does not grow.
- [Patterns](text/patterns.puck) for what one literal or a cursor cannot find: regular expressions in the style of RE#,
  with `&` for what two patterns both match, `~(...)` for what one does not, `_` for any letter and lookarounds. A match
  is the leftmost and longest one, and no pattern takes more than time in step with the text. `read` takes all memory
  from the source of the caller, matching takes none, and `make_whole` makes all states ahead, for where each machine has
  to give the same answer. The classes such as `\w` and `\p{Greek}` and the folding of case are those of Unicode. The
  terms and the machine under it read letters that are small numbers, apart from text.
  [PatternTables](text/patterntables.puck) matches by a written table, also in a world's tick, without a memory contract for the caller. For a
  table that is built into a program, `Patterns.table_words` and `Patterns.table_into` make it of the pattern's text in a
  constant, and `PatternTables.sealed` checks it there, also in a world, where `Patterns` runs only for the constant. A
  table that is loaded is checked once, where it is loaded.
- [Texts](text/texts.puck) for text that people or programs read by its letters: a cursor over its parts and lines, one
  part by its number, the line and the column of a byte, a search for a text, a whole word or the last place of a byte,
  how often a part stands and the text with another in its place, and numbers from digits and to them. Of the numbers with
  a point, `decimal_steps` is for who counts in steps such as hundredths, and rounds nothing. `rounded_fixed64` rounds a
  `fixed64` to so many places, `without_zeros` drops the zeros at the end, and `decimal_fixed64` and `decimal_unit64`
  write the shortest text that reads back as the same number. A text with a greatest length, such as a number, goes into a
  room of that length and cannot fail. One that grows is a [list](collections/lists.puck) of bytes with a supply. A
  `Texts.Writer` is for a room whose size something else has set, such as a line of a log, says whether anything is
  missing, and with `keep` gives back where a piece stands.
  [Utf8](text/utf8.puck) and [Utf16](text/utf16.puck) tell what the bytes spell, the second also how many units of UTF-16
  a text in UTF-8 has, as editors count places, and
  [Spellings](text/spellings.puck) which word or name somebody meant. [Paths](text/paths.puck) takes the path of a file
  apart and makes one from the root on, by the rules of Windows or of Linux, and [SystemErrors](text/systemerrors.puck)
  says of the numbers of both what a program may do about them, and puts them into words.
  [GitRules](text/gitrules.puck) says what the `.gitignore` files of a repository ignore, by the
  [patterns](text/gitpatterns.puck) of Git.
- [Fonts](text/fonts.puck) for the metrics of a font as a table of numbers: the glyph of a scalar, its advance and its
  places, and the kerning of two glyphs. `sealed` checks a table that is part of a program, and `checked` one that is
  loaded, once. A tick and a shader can read it.
  [TextLayouts](text/textlayouts.puck) places the glyphs of a text by such a table, in whole units: `lay` writes where
  each stands, with breaks between words, alignment and anchors, and `measure` says what it takes, also in a tick.
- [CommandLines](text/commandlines.puck) for the arguments of a program: its commands, options and operands are declared
  once, as structs, and from that come their typed values, the refusal that says what is wrong with which word, and the
  help. It takes no memory and prints nothing. The program gets its words from [`src/system`](../system/README.md).
- [Columns](text/columns.puck) for tables that people read in a terminal: texts at the left or the right end of so many
  columns, and numbers with a comma before each three digits.
- [Json](text/json.puck) for JSON that a type describes: `read` and `write` take a struct, and what the type says of its
  values is what the text has to keep to. Its `look` takes a few things out of a long document without the rest.
  [JsonSupplies](text/jsonsupplies.puck) does the same with a supply, for lists and maps of any length, and takes a document that
  arrives in pieces. [JsonTrees](text/jsontrees.puck) is for a document whose shape nobody knows before.
  [JsonCodecs](text/jsoncodecs.puck) has what the code calls that the compiler writes for a type, and what sorts the
  names of an object.
  [Decimals](text/decimals.puck) reads and writes the numbers of such texts exactly rounded, also the bits of a `float32`
  and of a number with 64 bits. [The contract](../../spec/json.md) has four short programs.
- For many bytes at a time, `block_at` of [Views](memory/views.puck) gives a view in blocks of 64 with the last one filled
  up, for `positions`, `look_up` and `pack`. [ByteWords](memory/bytewords.puck) takes eight bytes as one number, for views
  that are shorter than a block, and marks those of them that somebody looks for. [AsciiWords](text/asciiwords.puck)
  reads and writes the digits in such a word, and compares its letters without regard to capitals.
- [Readers](readers.puck) for numbers and texts in a layout of bytes that another program wrote, also numbers in
  groups of 7 bits (LEB128), which [Supplies](collections/supplies.puck) writes, and [Pens](pens.puck) for a record
  that is both written and read here, so that its order is said once.
- An [arena](memory/arenas.puck) for what dies together, a [heap](memory/heaps.puck) for what is freed one by one,
  a [reserve](memory/reserves.puck) for lists that die together and grow long,
  and a [buffer](memory/buffers.puck) for what is mostly short, begins on the stack and goes on in one of the two.
  Generic code takes any of them as a
  [source](memory/memory.puck), and one that frees the old block on a resize says so there.
- Two threads hand something on by a [shared word](memory/sharedwords.puck), written behind what it stands for and read in
  front of that. Plain loads and stores of two threads have no order. A [lock](memory/locks.puck) keeps them apart where
  one has to wait for the other, and sleeps by blocks of the caller's.
- [OperatorRules](maths/operatorrules.puck) for what an expression with the operators can become, such as `x * 8` with
  `x << 3`. The compiler makes all code simpler by these rules, so nobody imports them to calculate. What a function
  gives, such as `gcd(a = a, b = 0) => a`, is an `identity` behind that function.
- [Solver](maths/solver.puck) for whether bits can be such that some clauses hold: it gives the bits or a proof that there
  are none, and `holds` reads that proof without any search. [Circuits](maths/circuits.puck) makes the gates of what is
  worked out from numbers whose bits nobody knows, and finds where two ways give the same bit.
- [Samples](maths/samples.puck) for what somebody measured several times: the middle, between which two numbers it
  lies, their mean and how far off it may be, whether two rows of numbers are apart by more than chance, also from their sums alone, and which of many such
  answers count.
  [Fits](maths/fits.puck) finds what each part of a whole costs, by many wholes of which the parts are known.
- [Binomial](maths/binomial.puck) for exact confidence intervals, trials without a miss and Fisher's exact test.
- [Designs](maths/designs.puck) for minimum pair coverage and orthogonal runs with known interaction aliases.
- `hash(key, seed)` and [MulCrc.hash](hashing/mul_crc.puck) for table lookups. Maps and Indexes take the highest bits
  for the slot and read only the high 32 bits. Compare the keys. Limit how many keys a stranger can send.
  The hash may change with std. For files and states, take [Xxh128](hashing/xxh128.puck). Where someone could gain
  by a collision, take [Sha256](hashing/sha256.puck). For a P-384 signature, take [Sha384](hashing/sha384.puck), and
  [Sha1](hashing/sha1.puck) only for names that a protocol fixed long ago. Its `Hasher` watches on demand for texts that
  somebody [made to collide](hashing/sha1collisions.puck).
  For a test, [`SplitMix64.at`](procedural/splitmix64.puck) gives the numbers of its cases, a `SplitMix64.Stream` one
  after the other, and [Fnv](hashing/fnv.puck) one number for a long result.
  [Multipliers](hashing/multipliers.puck) has the factors that several of these share.
- For what chance decides in a world, [Random](procedural/random.puck) makes numbers, fractions, bell curves and a dealt
  hand of the words of its `random` sources. Something that carries luck of its own keeps a
  [Pcg32.Stream](procedural/pcg32.puck). [Weights](procedural/weights.puck) choose what is to come more often,
  [Permutations](procedural/permutations.puck) deal without a deck, and [Sequences](procedural/sequences.puck) take the
  place of draws where these should lie evenly. [Philox](procedural/philox.puck) is the function behind the sources.
  [Lcg32](procedural/lcg32.puck) is one multiplication for each number, for the noise of a sound.
- For what a place decides, [Lattices](procedural/lattices.puck) has a number for each cell of a grid.
  [Noise](procedural/noise.puck) says which of the smooth fields to take, [Perlin](procedural/perlin.puck),
  [Simplex](procedural/simplex.puck) or [Cellular](procedural/cellular.puck), and [Octaves](procedural/octaves.puck) and
  [Flows](procedural/flows.puck) what to make of them. All of these are the same in a tick and in a shader.
  [BlueNoise](procedural/bluenoise.puck) strews things over a plane without an end by a density
  ([its tiles](procedural/bluetiles.puck)),
  [Scatters](procedural/scatters.puck) fills a rectangle so that nothing touches, and
  [Directions](procedural/directions.puck) are for round things. [Wilds](../../worlds/wilds/wilds.puck) shows most of them.
- For places and directions, [Vectors](maths/vectors.puck), [Rotations](maths/rotations.puck) as unit quaternions and
  [Transforms](maths/transforms.puck) for a frame within another. [Angles](maths/angles.puck) count in full turns, and
  [Headings](maths/headings.puck) are directions in the plane. [Rates](maths/rates.puck) divide a change per second among
  ticks without drift, and [Powers](maths/powers.puck) has logarithms and powers of numbers from 0 to 1.
  [Vectors](maths/vectors.puck) also has for single numbers the blend that is not clamped (`lerp`), the cubic ease
  (`eased`) and a step toward a target (`approach`), and [Wraps](maths/wraps.puck) keeps a place on a ring and finds the
  shorter way round it.
- For what a pass draws, [Quads](pictures/quads.puck) gives the corners of a square of two triangles,
  [Distances](pictures/distances.puck) the signed distances by which its outline is cut, [Paints](pictures/paints.puck)
  its colours and [Cameras](pictures/cameras.puck) its place on the screen, for a flat field or for a camera over ground.
- For whole numbers, [Integers](maths/integers.puck) divides with each way of rounding, takes a ratio of a number and
  rounds up to multiples. [Bits](maths/bits.puck) masks, walks the set bits of a word and permutes, also the bits of a
  square of 64 words, [Morton](maths/morton.puck) puts the cells of a grid in Z-order, and
  [Primes](maths/primes.puck) tests and factors 64 bits. [BigWords](maths/bigwords.puck) calculates with long numbers
  in the memory of its caller, and [BigIntegers](maths/bigintegers.puck) with signed ones as if they were small.
- For bodies in a world, start with [Boxes](physics/boxes.puck). [Broadphase](physics/broadphase.puck) finds the pairs that
  may touch, [Contacts](physics/contacts.puck) how far two convex solids are apart or in each other, by their
  [Supports](physics/supports.puck), and [Sweeps](physics/sweeps.puck) how far a sphere or a capsule gets.
  [Segments](physics/segments.puck) and [Cylinders](physics/cylinders.puck) have the exact nearest places.
  [Springs](physics/springs.puck) follow a target, [Flocks](physics/flocks.puck) steer in a swarm, and a
  [SpatialGrid](physics/spatialgrid.puck) finds the neighbours of one. [Rivers](physics/rivers.puck) lets water run over
  a map of heights, forwards and back.
- For somebody who moves, [Walkers](motion/walkers.puck) says where a body on foot wants to go, [Leaps](motion/leaps.puck)
  how it jumps, and [Footings](motion/footings.puck) takes it there by what [Touches](motion/touches.puck) feels: along walls,
  up stairs and with a lift. [Climbs](motion/climbs.puck), [Ledges](motion/ledges.puck) and [Swims](motion/swims.puck) are for
  walls and water, [Breaths](motion/breaths.puck) for strength that runs out, and [Regrets](motion/regrets.puck) forgives a
  late press. [Drives](motion/drives.puck) is for what goes along its nose, [Flights](motion/flights.puck) for the height of
  what flies, [Routes](motion/routes.puck) for a road or a patrol, and [Brakes](motion/brakes.puck) for stopping in time.
  [Framings](motion/framings.puck) keeps the camera of a game off the walls. For the picture of a body there are
  [Strides](motion/strides.puck), [Limbs](motion/limbs.puck) and [Keyframes](motion/keyframes.puck), and all of them count with
  [Turns](motion/turns.puck) and [Halvings](motion/halvings.puck).
- [UndoLogs](collections/undologs.puck) for what a state has to remember so that its steps can be undone:
  `UndoLogs.UndoLog(16, 512, 32)` has 16 lanes of 512 words and places for 2048 steps. A step pushes up to 64 bits at a
  time, and the oldest steps go as their room is needed.
- [Datagrams](datagrams.puck) for datagrams between games on several machines.
- [StateMachines](collections/statemachines.puck) for a step in one load and one shift, whose shifts
  [StatePacking](collections/statepacking.puck) searches for. [Populations](collections/populations.puck) is what the
  compiler calls for a population, and no author needs it.
- [Cpu](cpu.puck) says what the processor and the system can run. It is for the node and the host, not for a world.
- [Uuids](maths/uuids.puck) for names that nobody hands out: a UUID is a `u128` in the order of RFC 9562, so it
  compares, hashes and sorts as any number. It makes those of version 4 from the random bytes that you give it, one or
  a row of them, their text both ways, and the GUIDs of Windows. `Jobs.new_uuid` makes one that nobody can guess.
- For trials, [Decisions](trials/decisions.puck) is the list of numbers that a drawn input hangs on, and
  [Smaller](trials/smaller.puck) leaves some of them out until an input that fails is small.
  [Shortages](trials/shortages.puck) refuses one request for memory after the other, to see what code says that runs short.
  [Hands](trials/hands.puck) are random players, each a replay by its seed; `puckc hand` plays a world with many of them.
  [Findings](trials/findings.puck) is what a compute pass found that checked a tick, for `capture` to tell.
  [TrialTallies](trials/trialtallies.puck) counts what held and what did not, and writes the line that a program of trials ends with.
  A picture for debugging has to say its verdict beside its data: two people took two equal boards of 64 squares in
  `worlds/wilds` for different ones.
- A [list](collections/lists.puck) for what is read in order, a [map](collections/maps.puck) for what is found by a
  key, and a [set](collections/sets.puck) for keys alone. An [index](collections/indexes.puck) finds by a key what
  already lies in numbered places, such as texts, and an [interner](collections/interners.puck) gives each text an id,
  its name, so that a name is taken for no other number. Compare contents with `a.equals(&b)`. Order matters for
  lists, rings and interners. Maps and sets can have their keys in different orders.
- [IdLists](collections/idlists.puck) gives each pushed row a typed id, starting at 1: declare
  `export id Value: u32 with IdLists`. Use [IdRanges](collections/idranges.puck) to walk consecutive ids (add `IdRanges`
  behind `with`), [IdMaps](collections/idmaps.puck) for another value per id (no `with` needed), and
  [IdSets](collections/idsets.puck) for membership at one bit per id (add `IdSets` behind `with` to walk members).
  `IdLists.write` and `IdLists.read` turn an id into text and back.
  Rows that die one by one in a state belong in a population.
- For what waits its turn, a [queue](collections/queues.puck) in a state and a [ring](collections/rings.puck) outside
  it. A `Queues.Queue(Order, 8)` holds up to eight orders. Its `pop` moves the others up and restores the last slot
  so the bytes and hash of a queue started with its defaults depend only on what still waits. A ring has any size,
  in memory that its owner gives. Its `pop` moves nothing. When full, `push` refuses, `push_or_overwrite` returns the
  oldest element it replaces, and `push_ring` of [Growable](collections/growable.puck) asks for more memory.
  Files and devices fill the two parts of `unused()` before `commit` or read from `used()` before `drop_first`,
  without a copy between. Work that has to stay known once it is done is a list and the index of the next
  one, and what is found by its number is an array.
- For what happened last, a [history](collections/histories.puck) in a state: `Histories.History(Summary, 256)` keeps the
  last 256 entries, and finds one by its step, a counter of the caller's such as the tick.
- For what should be the same twice, a [state diff](collections/statediffs.puck): `StateDiffs.StateDiff(64, 256)` lays
  the second time of a step over the first. What does not cancel names the step, the word and the bit, as after a
  rewind or a correction. Rows that will not come a second time go by `drop_step`, or `drop_from` for all from a step
  on.
- [Spans](collections/spans.puck) for many small groups in one large list: where each begins and how many it has.
  `lay_end_to_end` places groups of known sizes one behind the other, `holding` finds the run that holds an element, and
  `group` of [Sorts](collections/sorts.puck) sorts the numbers of things into groups by a small key, by counting.
- [PriorityQueues](collections/priorityqueues.puck) for what is taken by its urgency and not in the order it came: a
  binary heap in a list, by a rule of the caller's. [DisjointSets](collections/disjointsets.puck) for numbers that are
  joined into sets two at a time, and asked whether they are in one.
- [Graphs](collections/graphs.puck) for what leads to what among numbered things: which lie on a cycle, which each
  reach the other and in what order such groups come, what is
  reached from some of them, the shortest way from one to another, how many edges away each is, and an order with each
  behind what it leads to or in front of it. From a vertex to itself, `shortest_path` gives that vertex alone.
  Use `shortest_cycle` for a way back that takes at least one edge.
- [Growable](collections/growable.puck) reports allocation failure at each operation.
  [Supplies](collections/supplies.puck) lets a job check once at the end, and hands out copies, joined texts and the
  places where the lines of a text begin.
- For what players do, take the seat that says it best: a [gamepad](input/gamepads.puck) whatever somebody holds,
  [all devices of a player](input/playerdevices.puck), the [commands](input/bindings.puck) of a world by a table that can
  change, or [text](input/textinput.puck). [Glyphs](input/glyphs.puck) names and draws a control as the maker of the device
  does, and [Haptics](input/haptics.puck) says what the device does. A program with a window of its own reads
  [Devices](input/devices.puck). [HitTests](input/hittests.puck) says which pixel of a picture lies under a point.
  [Controls](input/controls.puck) has the names of all that a player can touch, [GamepadModels](input/gamepadmodels.puck)
  the kinds of devices, [Motion](input/motion.puck) how somebody holds a gamepad, [InputRequests](input/inputrequests.puck)
  what a window asks of the system, and [Focus](input/focus.puck) which of several programs has the focus.
  [ReplayFiles](input/replayfiles.puck) reads a [replay](../../spec/input.md#10-replays) that people write, and
  [ReplayedDevices](input/replayeddevices.puck) does what its players do, with devices that nobody holds.
- [Drivers](input/drivers.puck) reads the reports of gamepads for whoever has a device open. Behind it are
  [GamepadReports](input/gamepadreports.puck), which all share, [DualSenses](input/dualsenses.puck),
  [Steams](input/steams.puck), [Switches](input/switches.puck), and the [Descriptors](input/descriptors.puck) of HID.
  [Evdevs](input/evdevs.puck) and [SteamInputs](input/steaminputs.puck) are for Linux.
  [GamepadSources](input/gamepadsources.puck) is which gamepads a window was told to take.
- [Bit sets](collections/bitsets.puck) for sets of small numbers, one bit for each: what lies on a board, which rows
  changed, or which places are taken, of which `first_absent` gives the first free one. `BitSets.Set(361)` lies in state
  and takes a number of the type `u32 in 0..361` without a check. They go over their numbers up and down, take or ask
  many that follow each other, and unite, intersect, subtract and compare whole sets, several words at a time.
  [BitWords](collections/bitwords.puck) does the same with a view of `u64`, for a set whose size only the program knows.
  There a number that may have no word needs an `else`.
- [Atomic bit sets](collections/atomicbitsets.puck) for the same sets where several threads change and walk them without a
  lock. `add` and `remove` tell which thread made the change.
- [Sorts](collections/sorts.puck) for a stable order, in scratch space for as many elements again. `sort(items, scratch)` goes by
  the order that numbers, `bool` and enums have of their own, `sort(items, scratch, less)` by a rule, and
  `sort_by_key(items, scratch, key)` by a `u64` that a block gives for each element. The first and the last are the
  faster ones, and so is `sort_pairs` for keys with an ID each in rows of their own. If the
  checker cannot prove that the elements fit, the call needs an `else`. With a supply, its `sort` takes that memory and
  remembers a shortage. `sort_places` needs none for up to 4,096 elements, and moves large ones only once.
- [Grids](collections/grids.puck) for sets of cells on a grid: what is connected, near or in line. A `Grid(19, 19)` is
  a board of up to 128 by 128 cells that lies in saved state. A `Shape` is laid out as the program runs, for any size,
  holes, hexagons and wrapping edges. On an 8×8 grid in a `u64` the module also gives what is seen along rows, columns
  and diagonals.
- For requests to services, [HttpRequests](net/httprequests.puck) with [Jobs](net/jobs.puck); for who may send them,
  [Credentials](net/credentials.puck); and for things in a container of a cloud, [Storage](net/storage.puck). What they
  promise is a [contract](../../spec/identity.md). They reach the system by a [table](net/surroundings.puck) that
  [`src/net`](../net/README.md) fills, name no vendor, and are not for a world. [Azure](../azure/README.md) and
  [GitHub](../github/README.md) have sections of their own.
  Behind them are [Http](net/http.puck), the client for HTTP/1.1, and [Trusted](net/trusted.puck), which says where TLS may
  be missing. [HttpMessages](net/httpmessages.puck) reads the head of a request or a response for clients and servers of
  any kind, and refuses what two readers could understand in two ways. [JsonRpc](net/jsonrpc.puck) reads and writes the
  messages of JSON-RPC 2.0, also for a server that leaves out the version, and refuses a message in which a name stands
  twice. [ContentFrames](net/contentframes.puck) has the head with `Content-Length` before each message of the Language
  Server Protocol, and [Addresses](net/addresses.puck) reads and writes IPv4 addresses, with a port or without one. Who
  writes a credential fills a
  [Grant](net/admissions.puck), keeps keys as [Secrets](net/secrets.puck), and has [Pkce](net/pkce.puck) and
  [Jwts](net/jwts.puck) for a sign-in.
- [Cameras](pictures/cameras.puck) follow a body over ground, as state that a tick keeps, and project places for passes.
- [DotLetters](pictures/dotletters.puck) has digits, capitals and signs of 5 x 6 dots for passes that say a number or a word.
- [FontInks](pictures/fontinks.puck) draws letters from the ink of a baked font in a pass: the corners of the quad of a
  letter, the distance to its outline at a place, and how much of a pixel is inside.
- [DotFont](pictures/dotfont.puck) has the letters of DotLetters as a baked font, which needs no file: its metrics for a
  layout and its ink for FontInks.
- [Paints](pictures/paints.puck) has the daylight colours that worlds of one look share: ink, violet shadow, cream, teal and brass.
- [Cels](pictures/cels.puck) paints with them by ten rules, so that every game looks like the work of one hand: two values
  for a form, shade that is a colour, one tear for all edges, ink, air in steps. [Slants](pictures/slants.puck) shows a
  land from a slant without a vanishing point.
- [Layers](pictures/layers.puck) puts layers of depth before and behind one another, and says where a light throws the shadow of one onto another.
- [Pngs](pictures/pngs.puck) writes a picture as PNG, and [Deflates](pictures/deflates.puck) packs bytes for that and
  for whatever else reads zlib. [Inflates](pictures/inflates.puck) unpacks what anybody packed so, a stranger too, and
  stays within the room that it gets. [Adler32](hashing/adler32.puck) is the checksum of both.
- [Decks](emulators/humblegamingdeck/decks.puck) for a machine that plays the cartridges of the Nintendo Entertainment
  System, cycle by cycle: a `Deck` is a value without an address, so a copy of it is a save. [Its page](emulators/humblegamingdeck/README.md)
  says how to play one and what it is made of.
- [Bricks](emulators/humblegamingbrick/bricks.puck) for a machine that plays the cartridges of the Game Boy and the Game
  Boy Color, in fourteen builds of it: a `Brick` is such a value too, and two of them can have a cable between them.
  [Its page](emulators/humblegamingbrick/README.md) says how to play one, and how it makes the programs it starts with. Both
  machines stand side by side on the page of the [emulators](emulators/README.md).
- [Dates](time/dates.puck) counts calendar days in years 1 through 9999. Use `date.plus_days(1)` for tomorrow and
  `date.days_since(earlier)` for a signed count. [TimesOfDay](time/timesofday.puck) gives the time on a 24-hour clock.
  [Instants](time/instants.puck) combines a date and time in UTC to the nanosecond. `Instants.from_unix` takes whole
  seconds since 1970 and `unix_seconds` rounds down to the containing second, even before 1970.
  `from_unix_milliseconds` and `unix_milliseconds` do the same for the milliseconds of web pages and JSON, and
  `unix_nanoseconds` gives every moment as an `i128`.
  [Durations](time/durations.puck) has lengths of elapsed time. Use `at.plus(Durations.hours(24))` for 24 hours later.
  Two lengths are compared with `is_shorter` and combined with `plus`, `minus` and `times`, which give `none` where no
  length holds the answer. [Timers](time/timers.puck) has the readings of a timer, which a deadline is counted from.
  A program gets moments from [Time.now](../system/time.puck) and measures elapsed time with
  `Time.timer().since(start)`. Pass the moment to code that needs it.
  [TimeTexts](text/timetexts.puck) reads and writes calendar dates and RFC 3339 timestamps with an offset, writing UTC.
  For HTTP it writes IMF-fixdate and reads all three forms in years 1900 through 9999. Give `read_http` the current
  moment to resolve a two-digit year. A named time zone needs rules outside these modules.
- For the texts of these services, [Base64](text/base64.puck), [Urls](text/urls.puck) and [Xml](text/xml.puck). A key
  goes through `Base64.encode_secret` and `Base64.decode_secret`, which take and give `secret` bytes.
  [Crcs](hashing/crcs.puck) is for a checksum that a service asks for, and [Sha1](hashing/sha1.puck) only for the names
  that a protocol makes with it: it is no longer safe for anything else.

[Interfaces](interfaces/parts.puck) describe what is on a screen once, for a page of HTML and for a program that draws:
[the specification](../../spec/interfaces.md) says what each part and each style means on each target.
