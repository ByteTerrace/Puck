# JSON

[Json](../src/std/text/json.puck) reads and writes JSON of RFC 8259 (2017), [JsonSupplies](../src/std/text/jsonsupplies.puck)
does it with memory, [JsonTrees](../src/std/text/jsontrees.puck) keeps a document as a tree, and
[Decimals](../src/std/text/decimals.puck) has the numbers. This page says what all of them promise.

- [Four programs](#four-programs)
- [What is taken](#what-is-taken)
- [Names that are there twice](#names-that-are-there-twice)
- [Numbers](#numbers)
- [How each type looks](#types)
- [What is written](#what-is-written)
- [Limits](#limits)

## Four programs

**Settings from a file.** The struct says what may stand there, and the message what does not.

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

**The state of a world.** A `State` is data like any struct. It is written without memory, so a tick can do it, and
the scripts and clocks in it are left out.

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

**Three things out of a large document.** Nothing is made of the rest. It is passed by 64 bytes at a time.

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

**A table in the program.** The file is read while the program is made. What is wrong with it is told at the constant, with
the line and the column in the file.

```puck
module Levels
import Json

export struct Level { name: [u8] size: u32x2 in 1..=64 seed: u64 = 7 }
const levels: [Level] = Json.constant(file("vectors/levels.json"))

example { length(levels) == 2 and levels[0].name == "meadow" and levels[0].size == (8, 6) }
```

Use `Json.Reader` where the shape is known and `Json.look` where a few things of a long text are. A
[JsonTrees](../src/std/text/jsontrees.puck) tree is for a document whose shape nobody knows before, or that is asked
often. What holds lists of any length, maps or texts with escapes is read by `JsonSupplies.read_in`, which takes a
supply.

A program that answers requests reads a message where it lies. A member of the type `Json.Value` keeps the bytes that
stand there, so an `id` goes back as it came, and `member` and `items` of it look further. In a tree `written` gives the
same bytes. An answer is a struct that `write` puts into a room, and `JsonSupplies.push_text` puts one text behind a list that
grows. [JsonMessages](../tests/jsontrials/jsonmessages.puck) has both for a message of an editor.

## What is taken

A text is taken if it is one value of the grammar of RFC 8259 with nothing but blanks around it, and is UTF-8. The
[public suite](../cases/json-suite.puck) of 318 files is a case. What the RFC leaves open is decided so:

| Text | What becomes of it |
|---|---|
| A name twice in one object | Refused (`repeated`), [wherever that stands](#names-that-are-there-twice). With `Allows.repeated_names` the last one counts |
| Half of a surrogate pair, such as `"\ud83d"` | Refused. With `Allows.halves` it becomes U+FFFD, as for the messages of an editor |
| Bytes that are no UTF-8, a byte order mark, UTF-16 | Refused |
| Numbers of any length and size | Taken by `check` and by a tree. A type refuses what it does not hold |
| Members that the type has not | Refused (`unknown`), with the nearest name that it has. With `Allows.unknown_names` they are checked and passed by |
| Remarks, a comma behind the last element | Refused, unless `Allows.comments` and `Allows.trailing_commas` say otherwise |

A message has the line, the column (in units of UTF-16, as editors count), the JSON Pointer (RFC 6901) of the value and what
is wrong: `3:14: /items/2/price: ` and so on. The pointer has the names themselves, without the escapes of the text. The
message is one line: a control character in a name or a value stands in it as JSON writes one, such as `\n`, and a byte
that is no UTF-8 as U+FFFD. `Reader.fault` has the same as a value of `Json.Fault`, and
`Reader.fault_at` the byte. Where something is wrong, what was read before that stays in the struct.

`Json.look` does not check what it passes by: it goes by the quotes, the brackets and the remarks. Whoever has to know
that all of the text is JSON asks `check` first. What is asked of a `Json.Value` takes half of a surrogate pair for U+FFFD,
since a value does not know whether its reader allowed one.

## Names that are there twice

Two programs can each take another one of two values with one name, and then what the first one checked is not what the
second one does. RFC 7493 (I-JSON, 2015) forbids such names for that reason. A reader here refuses them wherever the object
stands: in a struct, an enum, a map, a list of entries or a tree, in a `Json.Value`, in the value of a member that the type has not,
among such members, and in `check`. Two names are the same if they say the same: `"a"` and `"\u0061"` are.

With `Allows.repeated_names` the last one counts, as if those before it were not there: nothing of them stays. So of
`{"p": {"x": 1}, "p": {"y": 2}}` the `x` of `p` is what it was before the text was read. The values before the last one have
to be JSON. In a list of entries and a map they also have to be of the type, and without a supply the list has to have
room for all of them. A tree has the last member of each name and no other.

`Json.look` compares no names, and of two that are the same it takes the first one. After a `check` that does not allow
them there are none. `JsonRpc.read` does not allow them in a message.

The names come from a stranger too. They are sorted by a number made of each and then by themselves, so n names of one
object take n log2 n comparisons at most, whoever chose them. For that each name takes two words of memory while its object is
open, and so does the object:

- **With a supply** there is as much of it as the text needs: in `JsonSupplies.read_in`, `JsonSupplies.check` and a tree.
- **Without one** 2,048 names and objects can be open at once (`Json.most_names`). A text with more is refused (`many`),
  unless whoever reads gives more room in `Reader.names`. The members of a struct count only if some are none that it has.

## Numbers

A number is a decimal of any length, and one rule makes a value of it:

- **Whole numbers** are exact, or the text is refused. `1.0`, `1e3` and `150e-1` are whole numbers, and `1.5` is none.
- **`fixed64` and `unit64`** take the nearest value, and the even one of two that are as near, whatever the number of
  digits is. That is how a literal in the source is read.
- **`float32`** takes the nearest value by the rule of IEEE 754, ties to even. What rounds to infinity is refused. JSON has
  nothing for infinity and for what is no number, so writing them is a fault.
- A range that the type has holds behind the rounding: `fixed64 in 0..=1` refuses `1.00001` and takes `1.000001`.

A value is written with the fewest digits that read back as the same value of its type: `0.1`, never
`0.100006103515625`. There is no type with 64 bits and a floating point in the language. `Decimals.bits_of` and
`Decimals.shortest_of` read and write its bits for the canonical form.

## Types

A type is data if every part of it is one of these. Else the call that asks for it says which part is none (`T011`).

| Type | In JSON |
|---|---|
| whole numbers of any width, `fixed64`, `unit64`, `float32` | a number |
| vectors | a list of as many numbers |
| `bool` | `true` or `false` |
| `enum` | the name of the variant. One that holds something is `{"name": what it holds}` |
| `enum E as "kind"` | an object whose member `kind` has the name, beside the members of what the variant holds |
| `flags` | a list of the names that are set |
| `T?` | the value or `null` (nested optionals such as `T??` are not JSON data, as JSON has only one `null`) |
| `[T; N]` | a list of exactly N |
| `struct` | an object with a member for each |
| `positional struct` | a list in the order of the members. The last ones can be missing if they begin with something |
| `[u8]`, `Lists.List(u8)` | a text |
| `[T]`, `Lists.List(T)` | a list of any length |
| `Maps.Map(K, V)` with a whole number or an `enum` as K | an object |
| `[Json.Entry(T)]`, or a list of them | an object whose names nobody knows before, in their order |
| `Json.Value` | any value. It is checked, and stays as it stands in the text |
| `Json.Perhaps(T)` | the value or `null`, for a member whose value holds views |
| a population of a state | a list of its members, without their IDs |

**Names.** `as "text"` as the last part of a member or a variant gives it another name: `by_id: u32 = 0 as "by-id"`.

**What may be missing.** A member that begins with something, or whose type does, may be left out, and then stays as it
was. A text or a list with such a beginning takes `null` for nothing. All others have to be there (`missing`).

**What is left out.** A member that begins with `none`, or with an empty text or list, is not written while it is that.
The members of a `State` are always written, since the state that reads them may hold something else.

**What a type says of its values** holds for the text. A number outside of its range is refused (`outside`), and so is a
struct whose members do not lie to each other as its `where` says (`promise`). So a value that was read is one that the
program could have made itself, and nothing has to be asked again.

**What belongs to the program** and not to the value is neither written nor read: the scripts, clocks and timers of a state.

**A form of one's own.** A module can give a type of its own these two functions, and they stand for it wherever it is part
of a value, also in other modules:

```text
export positional fn read_json(r: &Json.Reader, to: &Colour, at: u64) -> u64
export positional fn write_json(w: &Json.Writer, value: Colour, at: u64) -> u64
```

The first reads the value that begins at the byte `at` of `r.text`, by the pieces of Json such as `read_text` and
`read_whole`, and returns the place behind it, or 0 for a fault, which `outside` and `stop_in` note. The second writes
at `at` with `put_text` and the like, and returns the place behind that. If such a function reads another value that
can hold this one, it has to state a [`depth`](lang.md#functions-that-call-themselves).

The functions with an open type in `data` have no code in the library. The compiler writes a function of Puck for each type that
a module asks for, behind the items of that module, and checks it as it checks all else. So it is proved, runs on every
target and in a constant, and costs what the same code by hand does.

## What is written

- **Compact** without an indent: no blanks, members in the order of the declaration, and no more escapes than JSON
  asks for. A `/` and all beyond ASCII stand as they are.
- **In lines** with `Writer.indent`: each member and element on a line of its own, and a blank behind the colon.
- **Canonical** by `write_canonical`, as RFC 8785 has it: the names in the order of their units of UTF-16 and the numbers as
  JavaScript writes them, so that a digest or a signature can be made of it. A whole number is taken if the shortest
  decimal of the nearest binary64 is the same number: all up to 2^53 are, and 10^17 is. Any other is a fault (`outside`)
  and belongs into a text, such as 2^53 + 1 and 2^56, for which JavaScript writes 72057594037927940. So no two values that a
  type tells apart have one form. A `Json.Value` is a fault too (`kind`), since nobody put its bytes into that form.
  `JsonTrees.write` does so with a writer that is `is_canonical`. `JsonTrees.equals` says whether two values have one such
  text, so `1`, `1.0` and `1e0` are one value and the order of names counts for nothing. A number that has no canonical
  form equals only the same number, digit for digit.
- **JSON Lines** by `end_line` behind each value, and `read_next` until `is_done`.

A `Json.Value` is written with its bytes, after a check: a reader that allows nothing has to take them. A remark, a comma
behind the last element, half of a surrogate pair or a name twice makes `write` return `false` with the fault of such a
reader, also where the reader that the value came from allowed it. The check is a pass over the value.

Two entries with one name in a list of entries are a fault (`repeated`), since a reader refuses that text. To find them
`write` sorts the names of each such list, as `write_canonical` does to put them in order ([what that
takes](#names-that-are-sorted)).

The same value gives the same bytes on every machine and target.

A writer has a room of a fixed size. `written` gives `none` if the text did not fit, and `Writer.used` says how many bytes it
takes. `JsonSupplies.text_of` takes as much memory as it needs.

A text that arrives in pieces goes through a `JsonSupplies.Pieces`, which gives each value once its end came, or through a
`Json.Splitter`, which keeps no byte. `Pieces` keeps no more than its `most` bytes. Once a piece was left out, for that or
for want of memory, `add` returns `false`, and only the values that ended before it are given.

## Limits

A text comes from a stranger, so each of these has a number:

| Limit | Where | Usually |
|---|---|---|
| How deep values stand in each other | `Reader.most_deep`, at most 1,024 | 64 |
| How long the text is | `Reader.most_long`, at most 2^32 - 1 bytes | that |
| How much memory a value takes | the supply of `JsonSupplies` | what its owner gives |
| Texts with escapes, without a supply | `Reader.buffer` | none |
| Names to compare in what is open at once, without a supply | `Reader.names`, and `Writer.names` for a `Json.Value` | 2,048 with their objects |

Reading calls nothing in itself, whatever the text is, and nothing reads past its end. `JsonTrees.write` calls itself for
what lies in a value, at most 1,025 deep, and its stack is counted for all of that. [Whether a name is there
twice](#names-that-are-there-twice) takes n log n comparisons for n names. A map looks its keys up by their hash, and
[Maps](../src/std/collections/maps.puck) says what that promises.

### Names that are sorted

`write_canonical` puts the names of a list of entries, or of a map whose keys are numbers, in order, and `write` sorts
those of a list of entries to find two alike. For n names, with `JsonCodecs.most_sorted` = 2,048:

| Names | Memory beside the frame | Comparisons |
|---|---|---|
| up to 2,048 | none | n log2 n at most: merged |
| up to 4,096 | none | about n log2 n: sorted in place |
| more, with a supply (`JsonSupplies.text_of` and `canonical_of`) | 4 bytes a name of each such list | about n log2 n |
| more, without one | none | about n^2/2048 + n log2 4096, in batches of 4,096; n^2 log2 4096 / 4096 at most |

A writer has `Writer.order` for the room of a supply, which `JsonSupplies` fills when it writes the value once more. A
supply that has too little for it is no failure: the names are then sorted in batches.

`JsonTrees.write` sorts the names of each object with memory of its supply, in n log2 n comparisons.

A simulation can read and write JSON. Nothing of this has a clock, chance or a floating point, and a `float32` can be no part
of a value there.
