# 11 The same code for any type

**This page ends** when its part is built or dropped. The owner, 12-21: with functions handed around, this belongs to the ten and is built beside them.

**What an author cannot say.** `T` is a kind of number. A sort, a search, a queue, a grid or a pair of *things* is written again for each struct, or works on indices beside them.

```puck
struct Card { rank: u8 suit: u8 }

export struct Pair { a: T b: T } where T in any

export fn first(of: [T], that: fn(it: T) -> bool) -> T? where T in any { ... }

Sorts.order(of = hand, before = (a, b) { a.rank < b.rank })
```

The form is a proposal. `any` may be the wrong word, and a fact has to stay apart from a type in `where` ([settled](settled.md), 3).

**The question that decides it.** A function over a closed group is checked once for each member of the group, and its module lists every version. Here there is no list: the struct is declared by somebody who imports the function, and only signatures and PIR reach them. [Behaviour](behaviour-paper.md) (4) has the same
problem, and makes its versions in PIR, once, after linking. Two ways to hold against each other:
- **PIR with an open type:** the body is checked once with `T` closed to it, and PIR says "copy a `T`", "the size of a `T`"; linking fills it in, on the road that a behaviour takes. One mechanism for both.
- **The checked form travels** and the version is made where it is used. Better code earlier, but interfaces grow and the caller's key needs the body of the callee.

**What must hold**
- A function is checked where it is written, for everything that it says it takes. An author never sees an error inside somebody else's code.
- In the body a `T` can be copied, stored, passed, returned and handed to a behaviour. Whether two can be compared with `==`, and how a body asks for that, is to be decided; a field of a `T` cannot be reached.
- What `T` may be: numbers, vectors, `bool`, enums, structs, structs with facts (3), the name of a member of a population (1). Not pointers, views or behaviour at first. Say what an array and a struct with a script in it do.
- A struct open in `T` has one layout for each type that it is used with, and state, saves, live edits, hashes and `why` see an ordinary struct. Its name in a message is what the author wrote: `Pair(Card)`.
- The same machine code as the function written by hand for that struct. No cost where it is not used.

**Steps.** 1 functions over `[T]` and `T`, in one module and across modules; `first`, `count`, `reverse`, `shuffle`, `Sorts.order` on the things themselves. 2 structs open in `T`, in state. 3 a lane behind a question about lanes: `if N == 3 { return v.z }` in a function for two or three lanes is refused today (N010), and keeps a dozen
functions of std in two copies. 4 one lane more than `N` as a result (`Tx(N + 1)`), for the slope of a noise.
A capacity as a parameter of a struct (a queue of 32) is worth a line on the page: say what it would need.

**Meets:** 4 above all (`Checker.Generics.cs`, `Pir/Model.cs`, the expansion after linking are theirs first); 3 (`where`, `Interface.cs`: the type codes 18 and 19 are free for this part); 1 (`Types.cs`). It merges right after 4.
