# JSON

Puck provides several ways to read and write JSON (RFC 8259). Choose an
interface based on how much of the document you need, whether you know
its shape and who supplies the memory.

| Task | Interface |
|---|---|
| Read a known type or write into a fixed buffer | [`Json.Reader` and `Json.Writer`](../src/std/text/json.puck) |
| Extract a few fields from a large document | [`Json.look`](#input-syntax-and-validation) |
| Allocate storage for variable-length lists, maps or decoded strings | [`JsonRooms.read_in`](../src/std/text/jsonrooms.puck) |
| Explore an unfamiliar document or query it repeatedly | [`JsonTrees`](../src/std/text/jsontrees.puck) |
| Embed a file as a typed constant | [`Json.constant`](#four-programs) |

Start with the [examples](#four-programs), then check the [input rules](#input-syntax-and-validation),
[numeric conversions](#numbers), [type mappings](#types), [output
formats](#output-formats) and [resource limits](#limits).

## Four programs

### Validate settings

The destination type defines the allowed fields, ranges and defaults.
This reader permits comments and trailing commas. A volume of 300 still
fails the range check. The error identifies the location and the field.

```puck
module Settings
import Json

struct Settings { name: [u8] = "" volume: u32 in 0..=100 = 80 is_full: bool = false scale: fixed64 in 0.5..=4 = 1 }

/// Reads [text] into [to]. Returns nothing, or what is wrong with it.
positional fn read_settings(text: [u8], to: &Settings, line: &[u8]) -> [u8] {
  let r = stack(Json.Reader(text = text, allows = .comments | .trailing_commas))
  return if r.read(&to) then "" else r.message(&line)
}

example {
  let own = stack(Settings)
  let line = stack([u8; 200])
  read_settings("{ \"volume\": 30, // quiet\n  \"scale\": 1.5, }", &own, &line) == ""
  own.volume == 30 and own.scale == 1.5 and not own.is_full
  read_settings("{\"volume\": 300}", &own, &line)
      == "1:12: /volume: `volume` takes a whole number in 0..=100, and this is 300"
}
```

### Write world state

The writer uses the buffer supplied by the caller, so a tick can serialize
a `State` without allocating memory. The JSON contains the world's data
fields. It omits execution state such as scripts and clocks.

```puck
module Pond
import Json

struct Duck { x: fixed64 = 0 is_asleep: bool = false }
state { ducks: [Duck; ..=8] food: u32 = 3 }

tick { if food > 0 { food -= 1 } }

positional fn as_json(of: &State, to: &[u8]) -> [u8] {
  let w = stack(Json.Writer(to = &to))
  if not w.write(of) { return "" }
  return w.written() else ""
}

example {
  let s = stack(State)
  s.ducks.add(Duck(x = 1.5))
  as_json(&s, stack([u8; 200])) == "{\"ducks\":[{\"x\":1.5,\"is_asleep\":false}],\"food\":3}"
}
```

### Extract selected values

This example reads two top-level members and the name in the first element
of `granted`. It skips unrelated values without constructing a tree. The
scanner can process 64 bytes at a time. The final lookup uses an empty
decoding buffer, so a name that needs escape decoding takes the fallback
path just as a missing name does.

```puck
module Answers
import Json

struct Token { text: [u8] = "" seconds: u32 = 0 scope: [u8] = "" }

/// Fills [to], whose text lies in [document], or in [room] if it is written with escapes.
positional fn read_token(document: [u8], to: &Token, room: &[u8]) -> bool {
  let doc = Json.look(document)
  to.text = doc.member("access_token").text_of(&room) else { return false }
  to.seconds = doc.member("expires_in").whole() else { return false }
  to.scope = doc.at_pointer("/granted/0/name").text_of([]) else ""
  return true
}

example {
  let own = stack(Token)
  read_token(
    "{\"more\": [1, {}], \"access_token\": \"abc\", \"granted\": [{\"name\": \"read\"}], \"expires_in\": 3600}",
    &own,
    stack([u8; 100]),
  )
  own.text == "abc" and own.seconds == 3600 and own.scope == "read"
}
```

### Load a table at compile time

The compiler reads [levels.json](vectors/levels.json) relative to the
source file. The first level omits `seed`, so it uses the default of 7.
If the file contains an invalid value, the diagnostic on the constant
includes the line and column in the file.

```puck
module Levels
import Json

export struct Level { name: [u8] size: u32x2 in 1..=64 seed: u64 = 7 }
const levels: [Level] = Json.constant(file("vectors/levels.json"))

example { length(levels) == 2 and levels[0].name == "meadow" and levels[0].size == (8, 6) }
```

### Keep the source bytes alive

A view can refer to the original input or to the buffer used to decode
escapes. Keep that storage alive and unchanged for as long as the view is
in use. Copy a value if it must survive reuse of that storage.

For example, a request handler can keep an `id` as a `Json.Value` and
echo it in a normal response with its original spelling. Use `member` or
`items` to inspect its contents. In a tree, `written` gives the original
bytes. Use `write` for a response struct or `JsonRooms.push_text` to append
a string to a growing list. The [editor message example](../design/measuring/json/small.puck)
uses both techniques.

## Input syntax and validation

A complete document must be UTF-8 and contain exactly one JSON value.
Only JSON whitespace (space, tab, carriage return and line feed) can
surround it by default. The [public test cases](../cases/json-suite.puck)
cover 318 inputs.

Use `Json.look` for selective access. It follows quotes and brackets while
skipping values and can miss an error in an unrelated field. Call `check`
first if the entire document must be syntactically valid. Typed reads can
impose additional constraints.

| Input | Default behavior and options |
|---|---|
| A name twice in one object | Refused (`repeated`). With `Allows.repeated_names` the last one counts. `check` alone does not look for it, and `look` takes the first one |
| Unpaired UTF-16 surrogate, such as `"\ud83d"` | Rejected. `Allows.halves` substitutes the replacement character U+FFFD. |
| Invalid UTF-8, a byte order mark or UTF-16 input | Rejected |
| Syntactically valid number | `check` and a tree accept any magnitude or digit count within the input limit. A typed read checks representability. |
| Member absent from the destination type | Rejected (`unknown`) with a suggestion for the nearest name. `Allows.unknown_names` validates and skips the value. |
| Comments or a comma after the final element | Rejected unless enabled with `Allows.comments` or `Allows.trailing_commas`, respectively. |

### Diagnose a failed read

An error message begins with the line and column followed by a JSON
Pointer (RFC 6901). For example, in `3:14: /items/2/price:`, the failing
value is the price of the third item. Columns count UTF-16 code units.
For programmatic access, `Reader.fault` gives the `Json.Fault` code and
`Reader.fault_at` gives the byte offset.

A failed read can leave earlier assignments in the destination. If the
previous settings must survive a failed edit, read into a temporary
struct and replace the live settings only after success.

## Numbers

[Decimals](../src/std/text/decimals.puck) converts a decimal according
to the destination type. The input may contain arbitrarily many digits
within the document size limit.

- **Integers** require an exact whole number. `1.0`, `1e3` and `150e-1`
  represent 1, 1,000 and 15. A read of `1.5` fails.
- **`fixed64` and `unit64`** round to the nearest representable step.
  A tie goes to the even raw integer, as for a [source literal](arithmetic.md#conversions).
- **`float32`** uses IEEE 754 rounding to nearest, ties to even. A number
  that rounds to infinity is rejected. Writing infinity or NaN also fails.

Check declared ranges **after rounding**. For `fixed64 in 0..=1`,
`1.000001` rounds to 1 and is accepted. `1.00001` rounds one step above
1 and is rejected.

Ordinary numeric output uses the fewest digits that read back as the
same value of that type. For example, the `fixed64` value stored for
`0.1` prints as `0.1` even though its exact value is `0.100006103515625`.
Puck has no 64-bit floating-point type. For canonical output,
`Decimals.bits_of` and `Decimals.shortest_of` operate on the bits of
a binary64 value.

## Types

A type belongs to the `data` group if all its components have supported
representations. If a component is unsupported, the compiler identifies
it at the call site (`T011`).

| Type | In JSON |
|---|---|
| whole numbers of any width, `fixed64`, `unit64`, `float32` | a number |
| vectors | an array with one number per lane |
| `bool` | `true` or `false` |
| `enum` | the variant name as a string, or a single-member object such as `{"food":3}` for a variant with a payload |
| `enum E as "kind"` | an object containing `kind` (the variant name) alongside the payload fields |
| `flags` | an array of the names of the set flags |
| `T?` | the value or `null` |
| `[T; N]` | an array of exactly N elements |
| `struct` | an object with a member for each field, subject to the omission rules below |
| `positional struct` | an array in declaration order. Trailing fields with defaults may be omitted. |
| `[u8]`, `Lists.List(u8)` | a JSON string |
| `[T]`, `Lists.List(T)` | a variable-length array for other element types |
| `Maps.Map(K, V)` with a whole number or an `enum` as K | an object |
| `[Json.Entry(T)]` or a list of entries | an object with dynamic member names in input order |
| `Json.Value` | any value. It is checked, and stays as it stands in the text |
| `Json.Perhaps(T)` | the value or `null` when `T` contains views and cannot be used in `T?` |
| a population of a state | a list of its members, without their IDs |

### Field names, defaults and constraints

- **Rename a field or variant** by appending `as "text"`. For example,
  `by_id: u32 = 0 as "by-id"` uses the JSON name `by-id`.
- **On input**, a field with a default, including one supplied by its
  type, may be absent. In that case it retains its current value. A
  defaulted string or list also accepts `null` as empty. Other fields
  are required (`missing`).
- **On output**, omit a field if its default is `none`, an empty string
  or an empty list and its current value equals that default. Always
  write the data fields of a `State` because the destination may already
  hold other values. Scripts, clocks and timers are never read or written.
- **Validation** includes numeric ranges (`outside`) and relationships
  between fields expressed by a struct's `where` clauses (`promise`).

### Custom representations

A module can define these functions for its own type. They apply even
when the type is nested in another module's data.

```text
export positional fn read_json(r: &Json.Reader, to: &Colour, at: u64) -> u64
export positional fn write_json(w: &Json.Writer, value: Colour, at: u64) -> u64
```

`read_json` starts at byte offset `at` in `r.text`. Use helpers such as
`read_text` and `read_whole`. Return the offset immediately after the
value on success. Report an error with `outside` or `stop_in` and return
0 on failure. `write_json` uses helpers such as `put_text` and returns
the offset after the bytes written. A reader that can indirectly call
itself through a nested value must declare a
[`depth`](lang.md#recursive-functions).

For generic operations on `data`, the
[compiler](../src/compiler/checker/derived.puck) generates Puck functions
for the types requested by the calling module. It checks those functions
like handwritten code. The same checks and target support apply, including
constant evaluation, with the cost of the corresponding handwritten code.

## Output formats

- **Compact output** uses no extra whitespace and writes fields in
  declaration order. Escape only the characters JSON requires. Leave
  `/` and non-ASCII characters unchanged.
- **Indented output** uses `Writer.indent` to put each member and element
  on its own line, with a space after the colon.
- **Canonical output** uses `write_canonical` (RFC 8785). It sorts
  member names by UTF-16 code units and formats numbers as JavaScript
  does. Use this form when computing a digest or signing a document.
  A whole number that is not the same with 64 bits
  and a floating point, such as 2^53 + 1, is a fault (`outside`), and so is one of more than 17 digits: they belong into a
  text. So no two values that a type tells apart have one form.
- **JSON Lines** stores one value per line. Call `end_line` after writing each value. Read with `read_next` until `is_done`.

The same value gives the same bytes on every machine and target.

### Buffers and streaming

A writer uses a fixed-size buffer. If the output doesn't fit, `written`
returns `none` and `Writer.used` gives the required byte count.
`JsonRooms.text_of` allocates space from the caller's supply.

For input arriving in chunks, `JsonRooms.Pieces` assembles a value and
returns it when complete. `Json.Splitter` detects boundaries without
retaining the bytes.

## Limits

Set limits before reading external input. Depth and length constrain
different resources. A short document can be deeply nested, and a single
string can occupy most of a large document.

| Resource | Control | Default |
|---|---|---|
| Nested arrays and objects | `Reader.most_deep`, at most 1,024 | 64 |
| Input length | `Reader.most_long`, at most 2³² − 1 bytes | 2³² − 1 bytes |
| Allocated storage | Memory supply passed to `JsonRooms` | Caller-defined |
| Decoding escapes without a supply | `Reader.room` | No buffer |

Nothing calls itself, whatever the text is, and nothing reads past its end. Whether a name is there twice takes no more
time for each name the more there are. The exception is `write_canonical` of a list of entries or a map: without memory to
sort them in, it compares each with all others.

A simulation can read and write JSON. The simulation path uses no clock,
randomness or floating-point arithmetic. A value read or written in a
simulation cannot contain `float32`.
