namespace Puck.Compiler;

public static partial class Explain {
    // Minimal world with small state and no graphics passes.
    const string Bay = """
        world Bay {
          rate 60
          Tank()
          budget { cpu 32 KiB, gpu 1 MiB }
        }
        """;

    // Minimal graphics pass drawing one triangle, shared by shader diagnostic examples.
    const string Paint = """
        pass paint: graphics(screen, clear = (0, 0, 0, 1)) {
          vertex(i: vertex_index) -> position {
            (corner(i) + (0, shown(height)), 0, 1)
          }
          fragment -> color0 { (0, 1, 1, 1) }
          draw 3
        }
        """;

    /// <summary>All language diagnostic explanations keyed by code. The <c>front/explained</c> test verifies each code referenced by the compiler.</summary>
    public static readonly IReadOnlyList<Entry> All = [
        new("A001", "A variable is read on a path where nothing has been assigned to it yet.",
            """
            module Count
            fn last(n: u32) -> u32 {
              var x: u32
              if n > 0 { x = n }
              return x
            }
            """,
            """
            module Count
            fn last(n: u32) -> u32 {
              var x: u32 = 0
              if n > 0 { x = n }
              return x
            }
            """),
        new("A002", "A `migrate` block assigns each state field without arrays at most once, and names only fields that exist.",
            $$"""
            module Tank
            state {
              millilitres: u64 = 0
              retired litres
            }
            migrate {
              millilitres = u64(old.litres) * 1000
              millilitres = 1
            }
            {{Bay}}
            """,
            $$"""
            module Tank
            state {
              millilitres: u64 = 0
              retired litres
            }
            migrate { millilitres = u64(old.litres) * 1000 }
            {{Bay}}
            """) { Earlier = [$"module Tank\nstate {{ litres: u32 = 0 }}\n{Bay}\n"] },
        new("A003", "A state field, flag, or array element needs a default value when no default can be inferred.",
            """
            module Score
            state { count: i32 }
            """,
            """
            module Score
            state { count: i32 = 0 }
            """),
        new("A004", "A default must be a value the type can take: zero or a list of elements for an array, and a constant elsewhere.",
            """
            module Desk
            struct Seat { score: i64 }
            state { seats: [Seat; 3] = 1 }
            """,
            """
            module Desk
            struct Seat { score: i64 }
            state { seats: [Seat; 3] = 0 }
            """),
        new("A005", "`break` and `continue` are allowed only inside a loop.",
            """
            module Loop
            fn f(n: u32) -> u32 {
              if n > 4 { break }
              return n
            }
            """,
            """
            module Loop
            fn f(n: u32) -> u32 {
              var last: u32 = 0
              for i in 0..8 {
                if i > n { break }
                last = i
              }
              return last
            }
            """),
        new("A006", "A statement after `return`, `break` or `continue` on every path can never run.",
            """
            module Once
            fn one() -> u8 {
              return 1
              return 2
            }
            """,
            """
            module Once
            fn one() -> u8 { return 1 }
            """),
        new("A007", "A function with a return type must return a value on every path, and a graphics stage must return its output.",
            """
            module Sign
            fn positive(x: i32) -> i32 {
              if x > 0 { return x }
            }
            """,
            """
            module Sign
            fn positive(x: i32) -> i32 {
              if x > 0 { return x }
              return 0
            }
            """),
        new("A008", "A binding requires a type or an initial value.",
            """
            module Bind
            fn f() -> u32 {
              var n
              n = 1
              return n
            }
            """,
            """
            module Bind
            fn f() -> u32 {
              var n: u32 = 0
              n = 1
              return n
            }
            """),
        new("A010", "A `match` statement must cover every variant of its enum.",
            """
            module Light
            enum Phase { idle busy }
            fn level(p: Phase) -> u8 {
              var n: u8 = 0
              match p {
                idle { n = 1 }
              }
              return n
            }
            """,
            """
            module Light
            enum Phase { idle busy }
            fn level(p: Phase) -> u8 {
              var n: u8 = 0
              match p {
                idle { n = 1 }
                busy { n = 2 }
              }
              return n
            }
            """),
        new("A011", "The `else` block of a fallible binding must exit on every path with `return`, `break`, or `continue`.",
            """
            module Pick
            fn get(n: u64?) -> u64 {
              let m = n else { let nothing = 0 }
              return m
            }
            """,
            """
            module Pick
            fn get(n: u64?) -> u64 {
              let m = n else { return 0 }
              return m
            }
            """),
        new("A012", "A `match` statement must list every variant without an `else` arm so new variants surface every match site.",
            """
            module Light
            enum Phase { idle busy }
            fn level(p: Phase) -> u8 {
              var n: u8 = 0
              match p {
                idle { n = 1 }
                busy { n = 2 }
                else { n = 3 }
              }
              return n
            }
            """,
            """
            module Light
            enum Phase { idle busy }
            fn level(p: Phase) -> u8 {
              var n: u8 = 0
              match p {
                idle { n = 1 }
                busy { n = 2 }
              }
              return n
            }
            """),
        new("A013", "A local that a script reads after a `wait` is saved until then, so it declares its type, as a state field does.",
            """
            module Bell
            state { rings: u32 = 0 }
            script ring() {
              let before = rings
              wait 2 seconds
              rings = before
            }
            """,
            """
            module Bell
            state { rings: u32 = 0 }
            script ring() {
              let before: u32 = rings
              wait 2 seconds
              rings = before
            }
            """),
        new("D001", "A `///` comment documents only a module, an export, an interface or a member; anywhere else, write `//`.",
            """
            module Note
            /// Returns one.
            fn one() -> u8 { return 1 }
            """,
            """
            module Note
            // Returns one.
            fn one() -> u8 { return 1 }
            """),
        new("D002", "A name in backticks in a `///` comment resolves to a declaration in scope, an import or the language.",
            """
            module Note
            /// Returns `count` plus one.
            export fn next(n: u32 in 0..100) -> u32 { return n + 1 }
            """,
            """
            module Note
            /// Returns `n` plus one.
            export fn next(n: u32 in 0..100) -> u32 { return n + 1 }
            """),
        new("D003", "A code name in a `///` comment is written in backticks.",
            """
            module Note
            /// Returns one more than max_count allows.
            export fn next(n: u32 in 0..100) -> u32 { return n + 1 }
            """,
            """
            module Note
            /// Returns `n` plus one.
            export fn next(n: u32 in 0..100) -> u32 { return n + 1 }
            """),
        new("E001", "Floating-point numbers stay out of simulation, `property` and `example`; they belong to shaders, and a shader built-in to a pass.",
            """
            module Glow
            state { level: float32 = 0 }
            """,
            """
            module Glow
            state { level: fixed64 = 0 }
            """),
        new("E002", "Simulation (`tick`, `begin` and `migrate`) runs no node code: no raw memory, host or foreign calls.",
            """
            raw module Count
            state { n: u32 = 0 }
            tick { atomic_add(u32, null, 1) }
            """,
            """
            module Count
            state { n: u32 = 0 }
            tick { n = wrap(n + 1) }
            """),
        new("E003", "A shader runs only what the GPU subset allows: shader arithmetic, small tables and no node code.",
            $$"""
            module Paint
            state { height: fixed64 = 0 }
            pass paint: graphics(screen, clear = (0, 0, 0, 1)) {
              vertex(i: vertex_index) -> position {
                (corner(i) + (0, shown(height)), float32((i - 5) % 3), 1)
              }
              fragment -> color0 { (0, 1, 1, 1) }
              draw 3
            }
            """,
            $$"""
            module Paint
            state { height: fixed64 = 0 }
            {{Paint}}
            """),
        new("E004", "A function that calls itself, directly or through others, states how deep: `depth N`, or a formula that each call is proved to make smaller.",
            """
            module Halve
            fn steps(n: u32) -> u32 {
              if n <= 1 { return 0 }
              return wrap(1 + steps(n = n / 2))
            }
            """,
            """
            module Halve
            fn steps(n: u32) -> u32 depth 32 {
              if n <= 1 { return 0 }
              return wrap(1 + steps(n = n / 2))
            }
            """),
        new("E005", "Shaders read state only through `shown`, and random draws (`next` or `draw`) are allowed only in `begin` and `tick`.",
            """
            module Paint
            state { height: fixed64 = 0 }
            pass paint: graphics(screen, clear = (0, 0, 0, 1)) {
              vertex(i: vertex_index) -> position {
                (corner(i) + (0, height), 0, 1)
              }
              fragment -> color0 { (0, 1, 1, 1) }
              draw 3
            }
            """,
            $$"""
            module Paint
            state { height: fixed64 = 0 }
            {{Paint}}
            """),
        new("E006", "`corner` returns a triangle's vertices inside a vertex shader and is disallowed elsewhere.",
            """
            module Corner
            state { height: fixed64 = 0 }
            tick { let c = corner(0) }
            """,
            $$"""
            module Corner
            state { height: fixed64 = 0 }
            {{Paint}}
            """),
        new("E007", "`shown` reads a state field, a member or a proved index of one, or the difference of two fixed-point fields, as the frame saw it.",
            """
            module Paint
            state { height: fixed64 = 0 }
            pass paint: graphics(screen, clear = (0, 0, 0, 1)) {
              vertex(i: vertex_index) -> position {
                (corner(i) + (0, shown(i)), 0, 1)
              }
              fragment -> color0 { (0, 1, 1, 1) }
              draw 3
            }
            """,
            $$"""
            module Paint
            state { height: fixed64 = 0 }
            {{Paint}}
            """),
        new("E008", "A foreign callback, a function with a body under `foreign`, takes a fixed convention such as `win64` or `sysv`, never `c`.",
            """
            raw module Main
            foreign c {
              fn window(handle: ptr, message: u32) -> i64 { return 0 }
            }
            entry(start: ptr) -> u32 { return 0 }
            """,
            """
            raw module Main
            foreign win64 {
              fn window(handle: ptr, message: u32) -> i64 { return 0 }
            }
            entry(start: ptr) -> u32 { return 0 }
            """),
        new("E009", "Fixed calling conventions and `host.sym` reach the operating system, so they need an entry point, a native library or a platform implementation.",
            """
            raw module Lib
            foreign win64 {
              fn pointer(x: u32) -> u32
            }
            """,
            """
            raw module Lib
            foreign c {
              fn pointer(x: u32) -> u32
            }
            """),
        new("E010", "A module that implements an interface keeps each function within the effects the interface allows: a `pure` function runs no node code.",
            """
            interface Clock {
              fn now(at: ptr) -> u64 pure
            }
            raw module Fake implements Clock
            export fn now(at: ptr) -> u64 { return load(u64, at) }
            """,
            """
            interface Clock {
              fn now(at: ptr) -> u64
            }
            raw module Fake implements Clock
            export fn now(at: ptr) -> u64 { return load(u64, at) }
            """),
        new("E011", "A view of a stack buffer cannot outlive the function that made it.",
            """
            raw module Scratch
            export fn f() -> [u8] {
              let buffer = stack([u8; 64])
              return buffer[0..8]
            }
            """,
            """
            raw module Scratch
            export fn f(into: [u8; 64]) -> u64 {
              let buffer = stack([u8; 64])
              return length(buffer[0..8])
            }
            """),
        new("E012", "Raw memory, addresses and foreign calls belong to `raw` modules.",
            """
            module Peek
            fn read(p: ptr) -> u32 { return load(u32, p) }
            """,
            """
            raw module Peek
            fn read(p: ptr) -> u32 { return load(u32, p) }
            """),
        new("E013", "`discard` skips a pixel and is allowed only inside a `fragment` stage.",
            """
            module Skip
            fn f() { discard }
            """,
            """
            module Skip
            fn f() { }
            """),
        new("E014", "While a reference into an optional payload is held, nothing writes the place it came from.",
            """
            raw module Units
            struct Unit { n: u32 }
            fn f(v: &[Unit?; 2]) {
              if let u = &v[0] {
                v[0] = none
                u.n = 1
              }
            }
            """,
            """
            raw module Units
            struct Unit { n: u32 }
            fn f(v: &[Unit?; 2]) {
              if let u = &v[0] { u.n = 1 }
              v[1] = none
            }
            """),
        new("E015", "Only a script can wait. A function, `begin` and `tick` end within the tick in which they began.",
            """
            module Bell
            state { on: bool = false }
            fn ring(own: &State) {
              own.on = true
              wait 2
              own.on = false
            }
            """,
            """
            module Bell
            state { on: bool = false }
            script ring() {
              on = true
              wait 2
              on = false
            }
            """),
        new("E016", "A script that starts or stops itself would lose that at its next `wait`, so it is refused, also through a function. The script of a population's member can start itself for another member.",
            """
            module Bell
            state { rings: u32 = 0 }
            script ring() {
              rings = sat(rings + 1)
              wait 2
              ring()
            }
            """,
            """
            module Bell
            state { rings: u32 = 0 }
            script ring() {
              while true {
                rings = sat(rings + 1)
                wait 2
              }
            }
            """),
        new("E017", "The limits of a recursive function are a depth in `1..=65536` and a `bound` on all calls, which can be left out where the depth allows at most 4294967295. Functions that call each other state the same.",
            """
            module Ways
            fn ways(east: u32, north: u32) -> u32 depth 40 {
              if east == 0 or north == 0 { return 1 }
              return wrap(ways(east = east - 1, north = north) + ways(east = east, north = north - 1))
            }
            """,
            """
            module Ways
            fn ways(east: u32, north: u32) -> u32 depth 40 bound 4096 {
              if east == 0 or north == 0 { return 1 }
              return wrap(ways(east = east - 1, north = north) + ways(east = east, north = north - 1))
            }
            """),
        new("F001", "A name after `from` is an earlier name of this one, so no other field, variant or instance may still use it.",
            """
            module Lift
            state {
              height: fixed64 = 0
              offset: fixed64 = 0 from height
            }
            """,
            """
            module Lift
            state {
              height: fixed64 = 0
              offset: fixed64 = 0 from lift
            }
            """),
        new("F002", "A retired name stays reserved, so it cannot name anything that is still in use.",
            """
            module Lift
            state {
              height: fixed64 = 0
              retired height
            }
            """,
            """
            module Lift
            state {
              height: fixed64 = 0
              retired depth
            }
            """),
        new("F003", "A state field's name is at most 64 characters, as its layout records it.",
            """
            module Long
            state { a_name_for_a_state_field_that_runs_on_for_more_than_sixty_four_characters: u8 = 0 }
            """,
            """
            module Long
            state { a_short_name: u8 = 0 }
            """),
        new("F004", "A `migrate` block that has no earlier state to read, or has already run, does nothing.",
            $$"""
            module Tank
            state { millilitres: u64 = 0 }
            migrate { millilitres = 5 }
            {{Bay}}
            """,
            $$"""
            module Tank
            state { millilitres: u64 = 0 }
            {{Bay}}
            """),
        new("F005", "A `migrate` block reads one earlier layout, so the worlds it migrates run one layout of its module.",
            """
            module Tank
            state {
              millilitres: u64 = 0
              level: u8 = 0
              retired litres
            }
            migrate { millilitres = u64(old.litres) * 1000 }
            world A {
              rate 60
              Tank()
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            world B {
              rate 60
              Tank()
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """,
            """
            module Tank
            state {
              millilitres: u64 = 0
              level: u8 = 0
              retired litres
            }
            world A {
              rate 60
              Tank()
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            world B {
              rate 60
              Tank()
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """) {
            Earlier = [
                "module Tank\nstate { litres: u32 = 0 }\nworld A {\n  rate 60\n  Tank()\n  budget { cpu 32 KiB, gpu 1 MiB }\n}\n",
                "module Tank\nstate {\n  litres: u32 = 0\n  level: u8 = 0\n}\nworld B {\n  rate 60\n  Tank()\n  budget { cpu 32 KiB, gpu 1 MiB }\n}\n",
            ],
        },
        new("L001", "A character that the language does not use stands outside a string or comment.",
            """
            module Odd
            fn f(a: u8, b: u8) -> bool { return a # b }
            """,
            """
            module Odd
            fn f(a: u8, b: u8) -> bool { return a != b }
            """),
        new("L002", "A numeric suffix must name a full numeric type (such as `0.5fixed64`), and character literals take no suffix.",
            """
            module Step
            const stride: fixed64 = 0.01f
            """,
            """
            module Step
            const stride: fixed64 = 0.01
            """),
        new("L003", "A string, character literal, or multiline string must be closed before its boundary.",
            """
            module Name
            fn name() -> [u8] { return "ferry }
            """,
            """
            module Name
            fn name() -> [u8] { return "ferry" }
            """),
        new("L004", "A string escape is one of `\\n`, `\\r`, `\\t`, `\\0`, `\\\"`, `\\\\` or a Unicode scalar such as `\\u{1F41F}`.",
            """
            module Name
            fn name() -> [u8] { return "a\qb" }
            """,
            """
            module Name
            fn name() -> [u8] { return "a\\qb" }
            """),
        new("L005", "A direction mark could make the source read differently from how it compiles, so it is written as an escape.",
            "module Name\nfn name() -> [u8] { return \"a\u202Eb\" }\n",
            "module Name\nfn name() -> [u8] { return \"a\\u{202E}b\" }\n"),
        new("L006", "Each line of a multiline string starts with at least as many spaces as the line that closes it.",
            """"
            module Poem
            fn text() -> [u8] {
              return """
                one line
              two lines
                """
            }
            """",
            """"
            module Poem
            fn text() -> [u8] {
              return """
                one line
                two lines
                """
            }
            """"),
        new("L007", "Source is UTF-8, so it holds no lone UTF-16 surrogate and no invalid byte.",
            "module Odd\n// a \uD800 alone\n",
            "module Odd\n// a \U0001F41F whole\n"),
        new("L008", "A quote that cannot end the text it stands in needs no escape.",
            """
            module Name
            fn name() -> [u8] { return "don\'t" }
            """,
            """
            module Name
            fn name() -> [u8] { return "don't" }
            """),
        new("L009", "A single-quoted character literal must be one ASCII character; put other text in double quotes.",
            """
            module Name
            const e = 'é'
            """,
            """
            module Name
            fn e() -> [u8] { return "é" }
            """),
        new("L010", "A single-quoted character literal must contain exactly one character.",
            """
            module Name
            const e = 'ab'
            """,
            """
            module Name
            const e = 'a'
            """),
        new("L011", "Control characters in a character literal must use an escape sequence such as `\\t`.",
            "module Name\nconst tab = '\t'\n",
            "module Name\nconst tab = '\\t'\n"),
        new("N001", "A name is not declared here, imported or built in.",
            """
            module Lift
            fn up(height: fixed64) -> fixed64 { return hieght + 1 }
            """,
            """
            module Lift
            fn up(height: fixed64) -> fixed64 { return height + 1 }
            """),
        new("N002", "An owner input already imports its module. Remove the extra `import`.",
            "module Keys export state { h: u8 = 0 } module M import Keys input keys: Keys",
            "module Keys export state { h: u8 = 0 } module M input keys: Keys", "import"),
        new("N002", "Choose a distinct name for each field or declaration in a scope.",
            "module M state { a: u8 = 0 a: u8 = 1 }",
            "module M state { a: u8 = 0 b: u8 = 1 }", "name"),
        new("N002", "Each parameter needs its own name.",
            "module M fn f(a: u8, a: u8) {}",
            "module M fn f(a: u8, b: u8) {}", "parameter"),
        new("N002", "Choose a function name other than `tick` or `migrate`.",
            "module M fn tick() {}",
            "module M fn step() {}", "reserved"),
        new("N002", "Give each variant one match arm.",
            "module M enum E { a b } fn f(x: E) { match x { a {} a {} b {} } }",
            "module M enum E { a b } fn f(x: E) { match x { a {} b {} } }", "arm"),
        new("N003", "A module has at most one of each block: `state`, `begin`, `tick`, `migrate`, and one of each setting in a world.",
            """
            module Count
            state { n: u32 = 0 }
            tick { n = wrap(n + 1) }
            tick { n = 0 }
            """,
            """
            module Count
            state { n: u32 = 0 }
            tick { n = wrap(n + 1) }
            """),
        new("N004", "An imported module is not among the sources given or the standard modules.",
            """
            module Main
            import Mth
            """,
            """
            module Main
            import Math
            module Math
            export fn one() -> u32 { return 1 }
            """),
        new("N005", "A calling convention or pass kind is one the language knows, and `foreign puck` names no library.",
            """
            raw module Lib
            foreign win32 {
              fn pointer(x: u32) -> u32
            }
            """,
            """
            raw module Lib
            foreign c {
              fn pointer(x: u32) -> u32
            }
            """),
        new("N006", "A type, constant or enum value is defined in terms of itself.",
            """
            module Loop
            const stride: u32 = stride + 1
            """,
            """
            module Loop
            const stride: u32 = 1
            """),
        new("N007", "`old` reads previous state and is allowed only inside a `migrate` block with a field name.",
            """
            module Lift
            state { height: fixed64 = 0 }
            tick { height = old.height }
            """,
            """
            module Lift
            state { height: fixed64 = 0 }
            tick { height = 0 }
            """),
        new("N008", "Only a function can be called: not a constant, a type or a variable.",
            """
            module Calls
            const most: u32 = 4
            fn f() -> u32 { return most() }
            """,
            """
            module Calls
            const most: u32 = 4
            fn f() -> u32 { return most }
            """),
        new("N009", "A function reads state and inputs only through its parameters; `tick`, `begin` and passes read them directly.",
            """
            module Lift
            state { height: fixed64 = 0 }
            fn twice() -> fixed64 { return height * 2 }
            """,
            """
            module Lift
            state { height: fixed64 = 0 }
            fn twice(height: fixed64) -> fixed64 { return height * 2 }
            """),
        new("N010", "A type, module or `host` has no member, variant or function by that name.",
            """
            module Pairs
            struct Pair { a: i32 b: i32 }
            fn third(p: Pair) -> i32 { return p.c }
            """,
            """
            module Pairs
            struct Pair { a: i32 b: i32 }
            fn third(p: Pair) -> i32 { return p.b }
            """),
        new("N011", "A `let`, a parameter or a read-only view `[T]` is not written; write through `var`, `&` or `&[T]`.",
            """
            module Count
            fn f() -> u32 {
              let n: u32 = 1
              n = 2
              return n
            }
            """,
            """
            module Count
            fn f() -> u32 {
              var n: u32 = 1
              n = 2
              return n
            }
            """),
        new("N012", "A graphics pass has a `vertex`, a `fragment` and a `draw`.",
            """
            module Paint
            state { height: fixed64 = 0 }
            pass paint: graphics(screen, clear = (0, 0, 0, 1)) {
              vertex(i: vertex_index) -> position {
                (corner(i) + (0, shown(height)), 0, 1)
              }
              fragment -> color0 { (0, 1, 1, 1) }
            }
            """,
            $$"""
            module Paint
            state { height: fixed64 = 0 }
            {{Paint}}
            """),
        new("N013", "Imports form no cycle, and a module never imports itself.",
            """
            module Main
            import Math
            export fn two() -> u32 { return 2 }
            module Math
            import Main
            export fn one() -> u32 { return 1 }
            """,
            """
            module Main
            import Math
            export fn two() -> u32 { return 2 }
            module Math
            export fn one() -> u32 { return 1 }
            """),
        new("N014", "A module that implements an interface exports exactly the interface's functions, in its order.",
            """
            interface Dice {
              fn roll(seed: u32) -> u32
            }
            module Fair implements Dice
            export fn toss(seed: u32) -> u32 { return seed }
            """,
            """
            interface Dice {
              fn roll(seed: u32) -> u32
            }
            module Fair implements Dice
            export fn roll(seed: u32) -> u32 { return seed }
            """),
        new("N015", "A module implements an interface that is declared among the sources.",
            """
            interface Dice {
              fn roll(seed: u32) -> u32
            }
            module Fair implements Die
            export fn roll(seed: u32) -> u32 { return seed }
            """,
            """
            interface Dice {
              fn roll(seed: u32) -> u32
            }
            module Fair implements Dice
            export fn roll(seed: u32) -> u32 { return seed }
            """),
        new("R001", "An integer or `unit64` result cannot be proved to fit its type.",
            """
            module Sum
            fn add(a: u8, b: u8) -> u8 { return a + b }
            """,
            """
            module Sum
            fn add(a: u8, b: u8) -> u16 { return u16(a) + u16(b) }
            """),
        new("R002", "A divisor may be zero.",
            """
            module Share
            fn share(total: u32, people: u32) -> u32 { return total / people }
            """,
            """
            module Share
            fn share(total: u32, people: u32 in 1..) -> u32 { return total / people }
            """),
        new("R003", "A signed division may divide the minimum value by `-1`, whose quotient overflows.",
            """
            module Share
            fn flip(a: i32, b: i32 in -2..=-1) -> i32 { return a / b }
            """,
            """
            module Share
            fn flip(a: i32 in -1000..=1000, b: i32 in -2..=-1) -> i32 { return a / b }
            """),
        new("R004", "A shift count may fall outside `0` to one less than the width of the type.",
            """
            module Bits
            fn down(a: u32, n: u32) -> u32 { return a >> n }
            """,
            """
            module Bits
            fn down(a: u32, n: u32 in 0..32) -> u32 { return a >> n }
            """),
        new("R005", "An index into a fixed array may fall outside it.",
            """
            module Sizes
            const sizes: [u32; 2] = [3, 7]
            fn last() -> u32 { return sizes[2] }
            """,
            """
            module Sizes
            const sizes: [u32; 2] = [3, 7]
            fn last() -> u32 { return sizes[1] }
            """),
        new("R006", "The lower bound of `clamp` may exceed its upper bound.",
            """
            module Bound
            fn f(x: i32) -> i32 { return clamp(x, 1, -1) }
            """,
            """
            module Bound
            fn f(x: i32) -> i32 { return clamp(x, -1, 1) }
            """),
        new("R007", "Rounding a fixed-point or floating-point value may exceed the target integer type.",
            """
            module Round
            fn whole(x: fixed64) -> i32 { return round(x) }
            """,
            """
            module Round
            fn whole(x: fixed64 in -1000..=1000) -> i32 { return round(x) }
            """),
        new("R008", "A stack buffer, array, view, struct or stack frame is larger than its limit.",
            """
            raw module Big
            export fn f() -> u64 {
              let b = stack([u8; 2097152])
              return length(b)
            }
            """,
            """
            raw module Big
            export fn f() -> u64 {
              let b = stack([u8; 4096])
              return length(b)
            }
            """),
        new("R009", "A loop may exceed its `bound`, or a counted loop without one may take more than 4,294,967,295 iterations.",
            """
            module Count
            fn total(n: u64) -> u64 {
              var sum: u64 = 0
              for i in 0..n { sum = wrap(sum + i) }
              return sum
            }
            """,
            """
            module Count
            fn total(n: u64 in 0..=1000) -> u64 {
              var sum: u64 = 0
              for i in 0..n { sum = wrap(sum + i) }
              return sum
            }
            """),
        new("R011", "A view index, slice end or byte range of `load` or `store` may fall outside the view.",
            """
            raw module Bytes
            export fn at(v: [u8], i: u64) -> u8 { return v[i] }
            """,
            """
            raw module Bytes
            export fn at(v: [u8], i: u64) -> u8 {
              if i >= length(v) { return 0 }
              return v[i]
            }
            """),
        new("R012", "A slice may start after it ends.",
            """
            raw module Bytes
            export fn part(v: [u8], a: u64, b: u64) -> u64 {
              if a <= length(v) and b <= length(v) { return length(v[a..b]) }
              return 0
            }
            """,
            """
            raw module Bytes
            export fn part(v: [u8], a: u64, b: u64) -> u64 {
              if a <= b and b <= length(v) { return length(v[a..b]) }
              return 0
            }
            """),
        new("R013", "A function taking or returning `u64x4` must be inlined into callers, so it must stay small and allocate no stack buffer.",
            """
            raw module Four
            fn mixed(v: u64x4) -> u64x4 {
              let room = stack(16)
              store(u64, room, v.x)
              return v ^ (v >> 7)
            }
            export fn f(p: [u8; 32]) -> u64 { return mixed(v = load(u64x4, p)).x }
            """,
            """
            raw module Four
            fn mixed(v: u64x4) -> u64x4 { return v ^ (v >> 7) }
            export fn f(p: [u8; 32]) -> u64 { return mixed(v = load(u64x4, p)).x }
            """),
        new("R014", "The argument to `sqrt` may be negative.",
            """
            module Root
            fn root(x: fixed64) -> fixed64 { return sqrt(x) }
            """,
            """
            module Root
            fn root(x: fixed64 in 0..) -> fixed64 { return sqrt(x) }
            """),
        new("R015", "A value may fall outside a declared range `in a..b`, or a range holds no values.",
            """
            module Slots
            fn slot(x: u32) -> u32 in 0..8 { return x }
            """,
            """
            module Slots
            fn slot(x: u32 in 0..8) -> u32 in 0..8 { return x }
            """),
        new("R016", "An exact fixed-point formula needs more than 256 bits, or a decimal has more than nine digits after the point.",
            """
            module Power
            fn fifth(x: fixed64) -> fixed64 { return x * x * x * x * x }
            """,
            """
            module Power
            fn fifth(x: fixed64) -> fixed64 {
              let square: fixed64 = x * x
              return square * square * x
            }
            """),
        new("R017", "Exact `==` or `!=` with a rounded fixed-point value may compare values between raw steps; round the formula once with a typed `let`.",
            """
            module Half
            fn same(e: fixed64) -> bool {
              let x = e * 0.5
              return x == e * 0.5
            }
            """,
            """
            module Half
            fn same(e: fixed64) -> bool {
              let x = e * 0.5
              let y: fixed64 = e * 0.5
              return x == y
            }
            """),
        new("R018", "`clamp` with one argument clamps to its destination's range, so it needs a destination with one.",
            """
            module Bound
            fn f(x: i32) {
              let n = clamp(x)
            }
            """,
            """
            module Bound
            fn f(x: i32) {
              let n = clamp(x, -10, 10)
            }
            """),
        new("R019", "Two draws from the same random source at the same index produce identical words; keep draw indices distinct.",
            """
            module Dice
            random luck
            state { total: u32 = 0 }
            tick {
              for k in 0..2 {
                total = wrap(total + random_at(luck, k) + random_at(luck, k + 1))
              }
            }
            """,
            """
            module Dice
            random luck
            state { total: u32 = 0 }
            tick {
              for k in 0..2 {
                total = wrap(total + random_at(luck, 2 * k) + random_at(luck, 2 * k + 1))
              }
            }
            """),
        new("R020", "A call must satisfy what the function's `where` asks, and a `return` what it says of `result`.",
            """
            module Purse
            fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken }
            fn after(bag: u32, asked: u32) -> u32 { return left(bag = bag, taken = asked) }
            """,
            """
            module Purse
            fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken }
            fn after(bag: u32, asked: u32) -> u32 {
              if asked <= bag { return left(bag = bag, taken = asked) }
              return 0
            }
            """),
        new("R021", "What a struct's `where` says holds in every value of it: prove it where one is made and at each write to a member.",
            """
            module Spans
            struct Span { low: i32 = 0 high: i32 = 0 } where low <= high
            fn moved(s: Span, by: i32 in 1..=9) -> Span {
              var made = s
              made.low = sat(made.low + by)
              made.high = sat(made.high + by)
              return made
            }
            """,
            """
            module Spans
            struct Span { low: i32 = 0 high: i32 = 0 } where low <= high
            fn moved(s: Span, by: i32 in 1..=9) -> Span {
              return Span(low = s.low, high = sat(s.high + by))
            }
            """),
        new("S001", "The parser expected one token and found another.",
            """
            module Lift
            state { offset fixed64 = 0.1 }
            """,
            """
            module Lift
            state { offset: fixed64 = 0.1 }
            """),
        new("S002", "A token stands where the grammar has no place for it.",
            """
            module Kinds
            flags Use: u32 { read = 1, write = 2 }
            """,
            """
            module Kinds
            flags Use: u32 { read = 1 write = 2 }
            """),
        new("S003", "A keyword cannot name a declaration.",
            """
            module Words
            const if: u32 = 1
            """,
            """
            module Words
            const when: u32 = 1
            """),
        new("S004", "A declaration or statement is not one the language has here, or stands outside a module.",
            """
            module Lift
            stat { height: fixed64 = 0 }
            """,
            """
            module Lift
            state { height: fixed64 = 0 }
            """),
        new("S005", "A `while` loop states its `bound N`; only node code may write `unbounded`.",
            """
            module Halve
            fn steps(n: u32) -> u32 {
              var m = n
              var count: u32 = 0
              while m > 1 {
                m = m / 2
                count = count + 1
              }
              return count
            }
            """,
            """
            module Halve
            fn steps(n: u32) -> u32 {
              var m = n
              var count: u32 = 0
              while m > 1 bound 32 {
                m = m / 2
                count = count + 1
              }
              return count
            }
            """),
        new("S006", "Types, expressions and statements nest at most 200 levels deep.",
            "module Deep\nconst x: u32 = " + new string('(', 201) + "1" + new string(')', 201) + "\n",
            "module Deep\nconst x: u32 = (1)\n"),
        new("S007", "Logic is written `and`, `or` and `not`.",
            """
            module Logic
            fn both(a: bool, b: bool) -> bool { return a && b }
            """,
            """
            module Logic
            fn both(a: bool, b: bool) -> bool { return a and b }
            """),
        new("S008", "Comparisons do not chain; join them with `and`.",
            """
            module Logic
            fn inside(n: i32) -> bool { return 0 < n < 3 }
            """,
            """
            module Logic
            fn inside(n: i32) -> bool { return 0 < n and n < 3 }
            """),
        new("S009", "A source file holds at most 1048576 UTF-16 code units.",
            "module Big\n//" + new string('-', Source.MostCharacters) + "\n",
            "module Big\n// A file of at most 1048576 UTF-16 code units.\n"),
        new("S010", "Where two readings are possible, such as `a or b and c`, parentheses say which is meant.",
            """
            module Logic
            fn any(a: bool, b: bool, c: bool) -> bool { return a or b and c }
            """,
            """
            module Logic
            fn any(a: bool, b: bool, c: bool) -> bool { return a or (b and c) }
            """),
        new("T001", "A value does not match the expected type and no implicit conversion applies.",
            """
            module Lamp
            fn lit(level: u32) -> bool { return level }
            """,
            """
            module Lamp
            fn lit(level: u32) -> bool { return level != 0 }
            """),
        new("T002", "A literal or constant lies outside the range of its type.",
            """
            module Big
            const count: i32 = 3000000000
            """,
            """
            module Big
            const count: i64 = 3000000000
            """),
        new("T003", "An integer type takes a whole number, not a fraction.",
            """
            module Count
            const count: i32 = 1.5
            """,
            """
            module Count
            const count: i32 = 2
            """),
        new("T004", "A vector or tuple has the number of lanes or parts that its place expects.",
            """
            module Spot
            const at: fixed64x2 = (0, 0, 0)
            """,
            """
            module Spot
            const at: fixed64x2 = (0, 0)
            """),
        new("T005", "`fixed32` is for storage: convert it to `fixed64` to compute with it.",
            """
            module Small
            fn add(a: fixed32, b: fixed64) -> fixed64 { return a + b }
            """,
            """
            module Small
            fn add(a: fixed32, b: fixed64) -> fixed64 { return fixed64(a) + b }
            """),
        new("T006", "An operator or built-in that computes with numbers was given something else.",
            """
            module Lift
            fn up(height: fixed64, on: bool) -> fixed64 { return height + on }
            """,
            """
            module Lift
            fn up(height: fixed64, on: bool) -> fixed64 { return height + (if on then 1 else 0) }
            """),
        new("T007", "This type has no order, or its values compare only inside `all` or `any`, as vectors do.",
            """
            module Move
            fn below(a: fixed64x2, b: fixed64x2) -> bool { return a < b }
            """,
            """
            module Move
            fn below(a: fixed64x2, b: fixed64x2) -> bool { return all(a < b) }
            """),
        new("T008", "State is saved and moved between machines, so it holds no address or view.",
            """
            module Hold
            state { at: ptr = 0 }
            """,
            """
            module Hold
            state { at: u64 = 0 }
            """),
        new("T009", "An input is a seat record, an owner module or a number, `bool` or enum, and only the last kind takes a default.",
            """
            module Lift
            input lever: [u8; 3]
            """,
            """
            module Lift
            struct Lever { held: u16 }
            input lever: Lever
            """),
        new("T010", "A struct has a member, an enum a variant and a flag set a flag; an enum has at most 256 variants.",
            """
            module Pairs
            struct Pair { }
            """,
            """
            module Pairs
            struct Pair { a: i32 }
            """),
        new("T011", "Bind the writable view from `stack` with an untyped `let`.",
            "module M fn f() { var a: [[u8; 2]; 2] = stack([[u8; 2]; 2]) }",
            "module M fn f() { let a = stack([[u8; 2]; 2]) }", "stack"),
        new("T011", "A struct that holds an array is made where it lies, and never returned.",
            "module M struct S { a: [u8; 2] = 1 } fn f() -> S { return S() }",
            "module M struct S { a: [u8; 2] = 1 } fn f(to: &S) { to = S() }", "struct"),
        new("T011", "Declare a constant table at module level.",
            "module M fn f() { let a = [1, 2] }",
            "module M const a: [u8; 2] = [1, 2]", "list"),
        new("T011", "Use parentheses for a vector.",
            "module M fn f() -> u32x2 { return [1, 2] }",
            "module M fn f() -> u32x2 { return (1, 2) }", "vector"),
        new("T011", "Read a table element by index.",
            "module M const a: [u8; 1] = [0] fn f() -> u8 { return a }",
            "module M const a: [u8; 1] = [0] fn f() -> u8 { return a[0] }", "table"),
        new("T011", "Return one element or fill a caller’s buffer.",
            "module M fn f() -> [u8; 1] { return [0] }",
            "module M fn f() -> u8 { return 0 }", "result"),
        new("T011", "Read array elements in place.",
            "module M struct S { a: [u8; 2] } fn f(s: &S) { let x = s.a }",
            "module M struct S { a: [u8; 2] } fn f(s: &S) { let x = s.a[0] }", "copy"),
        new("T012", "A foreign call passes only scalar ABI types, and a `foreign puck` function is not variadic.",
            """
            raw module Main
            foreign puck {
              fn pointer(x: u32, ...) -> u32
            }
            """,
            """
            raw module Main
            foreign puck {
              fn pointer(x: u32) -> u32
            }
            """),
        new("T014", "A type name is undeclared or cannot be used as a type here.",
            """
            module Dice
            state { rolls: array }
            """,
            """
            module Dice
            state { rolls: [u32; 6] }
            """),
        new("T015", "A constant is a number, a vector, `bool`, an enum, a struct of them or a table of them.",
            """
            module Step
            const stride: ptr = 0.01
            """,
            """
            module Step
            const stride: fixed64 = 0.01
            """),
        new("T016", "A table or array value has as many elements as its type, written in brackets.",
            """
            module Primes
            const primes: [u32; 3] = [2, 3]
            """,
            """
            module Primes
            const primes: [u32; 3] = [2, 3, 5]
            """),
        new("T017", "Values crossing module boundaries or `entry` must have fixed layouts: no view inside a returned struct, and `entry` takes one `ptr` and returns `u32`.",
            """
            raw module Wrong
            export struct Two { a: [u8] b: [u8] }
            export fn f(v: [u8]) -> Two { return Two(a = v, b = v) }
            """,
            """
            raw module Wrong
            export struct Two { a: [u8] b: [u8] }
            fn f(v: [u8]) -> Two { return Two(a = v, b = v) }
            """),
        new("T018", "Supply each missing argument in declaration order.",
            "module M fn f(x: u8) {} example { f() }",
            "module M fn f(x: u8) {} example { f(x = 1) }", "missing"),
        new("T018", "Remove extra arguments.",
            "module M fn f() {} example { f(1) }",
            "module M fn f() {} example { f() }", "extra"),
        new("T018", "Use `clamp` with a bounded destination or give both limits.",
            "module M fn f(x: i32) -> i32 { return clamp(x, -1) }",
            "module M fn f(x: i32) -> i32 { return clamp(x, -1, 1) }", "clamp"),
        new("T018", "`count` of a loop counts the steps that its `where` picks, and takes no block.",
            "module M fn f() -> u32 { return count(for i in 0..8 { i > 3 }) }",
            "module M fn f() -> u32 { return count(for i in 0..8 where i > 3) }", "count"),
        new("T019", "`sat` takes one integer operation, `wrap` an integer or `unit64` operation, and `abs` a signed value.",
            """
            module Size
            fn size(n: u32) -> u32 { return abs(n) }
            """,
            """
            module Size
            fn size(n: i32 in -1000..=1000) -> i32 { return abs(n) }
            """),
        new("T020", "Only arrays, views and vectors are indexed or sliced.",
            """
            module Lift
            fn first(height: fixed64) -> fixed64 { return height[0] }
            """,
            """
            module Lift
            fn first(height: fixed64x2) -> fixed64 { return height.x }
            """),
        new("T021", "A struct value names every member without a default, and a world binds each input once.",
            """
            module Pairs
            struct Pair { a: i32 b: i32 }
            fn make() -> Pair { return Pair(a = 1) }
            """,
            """
            module Pairs
            struct Pair { a: i32 b: i32 }
            fn make() -> Pair { return Pair(a = 1, b = 2) }
            """),
        new("T022", "An expression with no value cannot be used where a value is required.",
            "module Quiet fn tell() { } fn f() -> u32 { let n = tell() return 1 }",
            "module Quiet fn tell() { } fn f() -> u32 { tell() return 1 }", "value"),
        new("T022", "A constant whose value is a block says its type: its last expression gives the value.",
            "module Cube const cube = { let n: u32 = 3 n * n * n }",
            "module Cube const cube: u32 = { let n: u32 = 3 n * n * n }", "block"),
        new("T024", "Atomic operations work on `u32` and `u64`, or an enum or flag set backed by either; `add` only on the integers.",
            """
            raw module Lock
            export fn swap(p: ptr) -> i32 { return atomic_exchange(i32, p, 7) }
            """,
            """
            raw module Lock
            export fn swap(p: ptr) -> u32 { return atomic_exchange(u32, p, 7) }
            """),
        new("T025", "Each function in an interface implementation must match the interface's parameters and return type.",
            """
            interface Dice {
              fn roll(seed: u32) -> u32
            }
            module Fair implements Dice
            export fn roll(seed: u64) -> u32 { return 1 }
            """,
            """
            interface Dice {
              fn roll(seed: u32) -> u32
            }
            module Fair implements Dice
            export fn roll(seed: u32) -> u32 { return 1 }
            """),
        new("T026", "A reference `&T` is to a struct, an array or a view, and is passed, never stored where it could outlive what it names.",
            """
            module Count
            fn bump(n: &u32) { }
            """,
            """
            module Count
            struct Counter { n: u32 }
            fn bump(c: &Counter) { c.n = wrap(c.n + 1) }
            """),
        new("T027", "An enum or flag set is backed by an integer type that can hold its numbers.",
            """
            module Kinds
            enum Place: fixed64 { left = 0 right = 1 }
            """,
            """
            module Kinds
            enum Place: u8 { left = 0 right = 1 }
            """),
        new("T028", "Each variant or flag has its own number, and an enum without a backing type numbers nothing itself.",
            """
            module Kinds
            enum Place: u8 { left = 0 right = 0 }
            """,
            """
            module Kinds
            enum Place: u8 { left = 0 right = 1 }
            """),
        new("T029", "What a module exports uses only types that it also exports.",
            """
            module Tones
            enum Tone { low high }
            export fn tone() -> Tone { return .low }
            """,
            """
            module Tones
            export enum Tone { low high }
            export fn tone() -> Tone { return .low }
            """),
        new("T030", "`match` takes an enum, and each arm names one of its variants.",
            """
            module Count
            fn f(n: u32) -> u32 {
              var m: u32 = 0
              match n {
                idle { m = 1 }
              }
              return m
            }
            """,
            """
            module Count
            enum Phase { idle busy }
            fn f(p: Phase) -> u32 {
              var n: u32 = 0
              match p {
                idle { n = 0 }
                busy { n = 1 }
              }
              return n
            }
            """),
        new("T031", "`load` and `store` move numbers, vectors and structs of them; a `bool`, a view, or a struct holding one has no raw byte form.",
            """
            raw module Bytes
            export fn f(v: [u8]) -> bool {
              if length(v) == 0 { return false }
              return load(bool, v)
            }
            """,
            """
            raw module Bytes
            export fn f(v: [u8]) -> bool {
              if length(v) == 0 { return false }
              return load(u8, v) != 0
            }
            """),
        new("T032", "An optional value `T?` can be `none`, so it must be unwrapped before use; and `else` follows only what can fail.",
            """
            module Pick
            fn get(n: u64?) -> u64 { return n }
            """,
            """
            module Pick
            fn get(n: u64?) -> u64 {
              let m = n else { return 0 }
              return m
            }
            """),
        new("T033", "Name each unnamed argument.",
            "module M fn f(x: u8) {} example { f(1) }",
            "module M fn f(x: u8) {} example { f(x = 1) }", "names"),
        new("T033", "Pass named arguments in declaration order.",
            "module M fn f(x: u8, y: u8) {} example { f(y = 1, x = 2) }",
            "module M fn f(x: u8, y: u8) {} example { f(x = 2, y = 1) }", "order"),
        new("T033", "Use the declared parameter name.",
            "module M fn f(x: u8) {} example { f(y = 1) }",
            "module M fn f(x: u8) {} example { f(x = 1) }", "unknown"),
        new("T033", "Omit argument names for a `positional fn`.",
            "module M positional fn f(x: u8) {} example { f(x = 1) }",
            "module M positional fn f(x: u8) {} example { f(1) }", "positional"),
        new("T033", "Initialize struct members in declaration order.",
            "module M struct S { x: u8 y: u8 } fn f() { let s = S(y = 1, x = 2) }",
            "module M struct S { x: u8 y: u8 } fn f() { let s = S(x = 2, y = 1) }", "member"),
        new("T034", "A `u64x4` operation runs as four lanes or two halves only where each step can be split that way.",
            """
            raw module Four
            fn f(a: u64x4, b: u64x4) -> u64x4 { return wrap(a * (b >> 32)) }
            """,
            """
            raw module Four
            fn f(a: u64x4, b: u64x4) -> u64x4 { return a ^ (b >> 32) }
            """),
        new("T035", "A range bound applies to integers and fixed-point numbers, and a bound named after a parameter shares its type.",
            """
            module Slots
            fn slot(x: u32, n: u64) -> u32 in 0..n { return 0 }
            """,
            """
            module Slots
            fn slot(x: u32, n: u32) -> u32 in 0..=n { return 0 }
            """),
        new("T036", "`&state` passes a tick's own state to a function, so the module has a `state` block and the call stands alone.",
            """
            module Count
            fn bump(n: u32) -> u32 { return n }
            tick { let n = bump(n = &state) }
            """,
            """
            module Count
            state { n: u32 = 0 }
            fn bump(own: &State) { own.n = wrap(own.n + 1) }
            tick { bump(own = &state) }
            """),
        new("T037", "Write `.name` when the enum type is known; qualify with the enum name only when it cannot be inferred.",
            """
            module Light
            enum Phase { idle busy }
            fn busy(p: Phase) -> bool { return p == Phase.busy }
            """,
            """
            module Light
            enum Phase { idle busy }
            fn busy(p: Phase) -> bool { return p == .busy }
            """),
        new("T038", "An enum without a backing type has no numbers to convert to or from.",
            """
            module Light
            enum Phase { idle busy }
            fn number(p: Phase) -> u32 { return u32(p) }
            """,
            """
            module Light
            enum Phase: u8 { idle = 0 busy = 1 }
            fn number(p: Phase) -> u32 { return u32(p) }
            """),
        new("T039", "The type of a decimal, vector, binding or operand cannot be inferred from where it stands; give it one.",
            """
            module Infer
            fn f() -> u8 { return ~'0' }
            """,
            """
            module Infer
            fn f() -> u8 { return ~u8('0') }
            """),
        new("T040", "A `where` clause names a known family or lane count for each type parameter, and a `raw` module exports no generic function.",
            """
            module Same
            fn same(a: T) -> T where T in numeral { return a }
            """,
            """
            module Same
            fn same(a: T) -> T where T in integer { return a }
            """),
        new("T041", "No choice of a generic type or lane count fits every argument and the result together.",
            """
            module Same
            fn same(a: T) -> T where T in integer { return a }
            export fn g() -> u32 {
              let x = same(a = 5)
              return 1
            }
            """,
            """
            module Same
            fn same(a: T) -> T where T in integer { return a }
            export fn g() -> u32 {
              let x: u32 = same(a = 5)
              return x
            }
            """),
        new("T042", "A module draws from a source either by count, with `next`, or by index, with `draw`; a timeless source only by index.",
            """
            module Dice
            random luck
            state { total: u32 = 0 }
            tick {
              total = wrap(next_random(luck) + random_at(luck, 7))
            }
            """,
            """
            module Dice
            random luck
            random fate
            state { total: u32 = 0 }
            tick {
              total = wrap(next_random(luck) + random_at(fate, 7))
            }
            """),
        new("T043", "`==` and `!=` compare whole vectors by themselves, so `all` around `==` and `any` around `!=` say nothing more.",
            """
            module Meet
            export fn met(a: fixed64x2, b: fixed64x2) -> bool { return all(a == b) }
            """,
            """
            module Meet
            export fn met(a: fixed64x2, b: fixed64x2) -> bool { return a == b }
            """),
        new("T044", "A block handed to a function ends at its end: it cannot return from the function around it, nor leave the one that runs it.",
            """
            module Handed
            fn each(count: u32 in 0..=9, do: fn(i: u32)) { for i in 0..count { do(i = i) } }
            export fn odd(count: u32 in 0..=9) -> u32 {
              var sum: u32 = 0
              each(count = count, do = (i) {
                if i % 2 == 0 { return }
                sum = wrap(sum + i)
              })
              return sum
            }
            """,
            """
            module Handed
            fn each(count: u32 in 0..=9, do: fn(i: u32)) { for i in 0..count { do(i = i) } }
            export fn odd(count: u32 in 0..=9) -> u32 {
              var sum: u32 = 0
              each(count = count, do = (i) { if i % 2 != 0 { sum = wrap(sum + i) } })
              return sum
            }
            """),
        new("T045", "Behaviour of type `fn(...)` exists while compiling: a function calls it or hands it on, and no variable, member, result or array holds it.",
            """
            module Handed
            fn both(a: u32, b: u32, test: fn(v: u32) -> bool) -> bool {
              let kept = test
              return kept(v = a) and kept(v = b)
            }
            """,
            """
            module Handed
            fn both(a: u32, b: u32, test: fn(v: u32) -> bool) -> bool { return test(v = a) and test(v = b) }
            """),
        new("T046", "A parameter of type `fn(...)` is given a block with a name for each of its parameters, or the name of a function or behaviour that takes and gives the same.",
            """
            module Handed
            fn either(a: u32, b: u32, test: fn(v: u32) -> bool) -> bool { return test(v = a) or test(v = b) }
            export fn some_even(a: u32, b: u32) -> bool { return either(a = a, b = b, test = a % 2 == 0) }
            """,
            """
            module Handed
            fn either(a: u32, b: u32, test: fn(v: u32) -> bool) -> bool { return test(v = a) or test(v = b) }
            export fn some_even(a: u32, b: u32) -> bool { return either(a = a, b = b, test = (v) { v % 2 == 0 }) }
            """),
        new("T047", "A `where` that says facts compares sums of names and numbers; `where T in ...` limits a type.",
            """
            module Fields
            fn row(wide: u32, tall: u32, y: u32) -> u32 where wide * tall < 4096 { return y }
            """,
            """
            module Fields
            fn row(wide: u32, tall: u32, y: u32) -> u32 where y < tall { return y }
            """),
        new("T048", "A population `[T; ..=N]` lies in the state, by itself or in a struct, and a member is reached by its name, which may lead to nobody.",
            """
            module Meadow
            struct Sheep { mark: u32 }
            state { flock: [Sheep; ..=8] leader: flock.Id mark: u32 = 0 }
            tick { mark = flock[leader].mark }
            """,
            """
            module Meadow
            struct Sheep { mark: u32 }
            state { flock: [Sheep; ..=8] leader: flock.Id mark: u32 = 0 }
            tick { if let first = flock[leader] { mark = first.mark } }
            """),
        new("T049", "Code that leaves a type open with `where T in any` can move a `T`, keep it, hand it on and compare it with `==`. It knows no member, no order and no size.",
            """
            module Lists
            fn least(of: [T]) -> T? where T in any {
              var found = of[0] else { return none }
              for i in 1..length(of) { if of[i].rank < found.rank { found = of[i] } }
              return found
            }
            """,
            """
            module Lists
            fn least(of: [T], before: fn(a: T, b: T) -> bool) -> T? where T in any {
              var found = of[0] else { return none }
              for i in 1..length(of) { if before(a = of[i], b = found) { found = of[i] } }
              return found
            }
            """),
        new("W001", "A world or node states its tick rate with `rate`.",
            """
            module Tank
            state { level: u8 = 0 }
            world Bay {
              Tank()
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """,
            $$"""
            module Tank
            state { level: u8 = 0 }
            {{Bay}}
            """),
        new("W002", "A tick rate must be a positive integer dividing 50,400.",
            """
            module Tank
            state { level: u8 = 0 }
            world Bay {
              rate 11
              Tank()
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """,
            $$"""
            module Tank
            state { level: u8 = 0 }
            {{Bay}}
            """),
        new("W003", "Each input binds to a seat or instance of this world, and each seat is bound to something.",
            """
            module Lift
            struct Lever { held: u16 }
            input lever: Lever
            world Hall {
              rate 60
              seat pad
              Lift(lever = pda)
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """,
            """
            module Lift
            struct Lever { held: u16 }
            input lever: Lever
            world Hall {
              rate 60
              seat pad
              Lift(lever = pad)
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """),
        new("W004", "An instance binds its module's inputs by their names.",
            """
            module Lift
            struct Lever { held: u16 }
            input lever: Lever
            world Hall {
              rate 60
              seat pad
              Lift(levre = pad)
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """,
            """
            module Lift
            struct Lever { held: u16 }
            input lever: Lever
            world Hall {
              rate 60
              seat pad
              Lift(lever = pad)
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """),
        new("W005", "An instance binds every input of its module that has no default.",
            """
            module Lift
            struct Lever { held: u16 }
            input lever: Lever
            world Hall {
              rate 60
              seat pad
              Lift()
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """,
            """
            module Lift
            struct Lever { held: u16 }
            input lever: Lever
            world Hall {
              rate 60
              seat pad
              Lift(lever = pad)
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """),
        new("W006", "A world states its `cpu` and `gpu` budget, and a node a size for each of its pools.",
            """
            module Tank
            state { level: u8 = 0 }
            world Bay {
              rate 60
              Tank()
              budget { cpu 32 KiB }
            }
            """,
            $$"""
            module Tank
            state { level: u8 = 0 }
            {{Bay}}
            """),
        new("W007", "A budget names known items with sizes in `B`, `KiB`, `MiB` or `GiB`.",
            """
            module Tank
            state { level: u8 = 0 }
            world Bay {
              rate 60
              Tank()
              budget { cpu 16 kilobytes, gpu 1 MiB }
            }
            """,
            $$"""
            module Tank
            state { level: u8 = 0 }
            {{Bay}}
            """),
        new("W008", "A world's modules reach the host through the node, so none of them imports native code.",
            """
            raw module Lib
            foreign c "libc.so.6" {
              fn getpid() -> i32
            }
            export fn id() -> i32 { return getpid() }
            raw module sched takes Lib
            import Lib
            state { worlds: u32 = 0 }
            export fn run(host: Host, node: &State, boot: ptr) -> u32 {
              let id = Lib.id()
              return 0
            }
            node Box {
              os linux
              rate 60
              worlds 16
              retiring 2
              entry sched()
              budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
            }
            """,
            """
            raw module sched
            state { worlds: u32 = 0 }
            export fn run(host: Host, node: &State, boot: ptr) -> u32 { return 0 }
            node Box {
              os linux
              rate 60
              worlds 16
              retiring 2
              entry sched()
              budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
            }
            """),
        new("W009", "A node names its platform with `os windows` or `os linux`.",
            """
            raw module sched
            state { worlds: u32 = 0 }
            export fn run(host: Host, node: &State, boot: ptr) -> u32 { return 0 }
            node Box {
              os window
              rate 60
              worlds 16
              retiring 2
              entry sched()
              budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
            }
            """,
            """
            raw module sched
            state { worlds: u32 = 0 }
            export fn run(host: Host, node: &State, boot: ptr) -> u32 { return 0 }
            node Box {
              os windows
              rate 60
              worlds 16
              retiring 2
              entry sched()
              budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
            }
            """),
        new("W010", "A node starts at an `entry` instance whose module exports `run`.",
            """
            raw module sched
            state { worlds: u32 = 0 }
            export fn run(host: Host, node: &State, boot: ptr) -> u32 { return 0 }
            node Box {
              os windows
              rate 60
              worlds 16
              retiring 2
              budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
            }
            """,
            """
            raw module sched
            state { worlds: u32 = 0 }
            export fn run(host: Host, node: &State, boot: ptr) -> u32 { return 0 }
            node Box {
              os windows
              rate 60
              worlds 16
              retiring 2
              entry sched()
              budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
            }
            """),
        new("W011", "A node states how many worlds it holds and how many retiring plans it keeps, each from 1 to 65536.",
            """
            raw module sched
            state { worlds: u32 = 0 }
            export fn run(host: Host, node: &State, boot: ptr) -> u32 { return 0 }
            node Box {
              os windows
              rate 60
              worlds 16
              retiring 0
              entry sched()
              budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
            }
            """,
            """
            raw module sched
            state { worlds: u32 = 0 }
            export fn run(host: Host, node: &State, boot: ptr) -> u32 { return 0 }
            node Box {
              os windows
              rate 60
              worlds 16
              retiring 2
              entry sched()
              budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
            }
            """),
        new("W012", "A world that calls an interface instantiates exactly one module that implements it.",
            """
            interface Dice {
              fn roll(seed: u32) -> u32 pure
            }
            module Fair implements Dice
            export fn roll(seed: u32) -> u32 { return seed }
            module Table
            import Dice
            state { last: u32 = 0 }
            tick { last = Dice.roll(seed = 7) }
            world Bay {
              rate 60
              Table()
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """,
            """
            interface Dice {
              fn roll(seed: u32) -> u32 pure
            }
            module Fair implements Dice
            export fn roll(seed: u32) -> u32 { return seed }
            module Table
            import Dice
            state { last: u32 = 0 }
            tick { last = Dice.roll(seed = 7) }
            world Bay {
              rate 60
              Fair()
              Table()
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """),
        new("W013", "A world runs no `raw` module, and a node entry runs only the raw modules it allows.",
            """
            raw module Peek
            export fn read(p: ptr) -> u32 { return load(u32, p) }
            module Tank
            import Peek
            state { level: u8 = 0 }
            world Bay {
              rate 60
              Tank()
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """,
            $$"""
            module Tank
            state { level: u8 = 0 }
            {{Bay}}
            """),
        new("W014", "An owner input binds an earlier instance of the module it names, never the instance itself or a later one.",
            """
            module Keys
            export state { held: u8 = 0 }
            module Ferry
            input keys: Keys
            state { x: u8 = 0 }
            world Bay {
              rate 60
              Keys()
              Ferry(keys = Ferry)
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """,
            """
            module Keys
            export state { held: u8 = 0 }
            module Ferry
            input keys: Keys
            state { x: u8 = 0 }
            world Bay {
              rate 60
              Keys()
              Ferry(keys = Keys)
              budget { cpu 32 KiB, gpu 1 MiB }
            }
            """),
        new("X001", "Put `property` and `example` in any order before `workload`.",
            "module M fn f(x: u8) {} workload(x: u8) { f(x = x) } example { f(x = 1) }",
            "module M fn f(x: u8) {} example { f(x = 1) } workload(x: u8) { f(x = x) }", "order"),
        new("X001", "Tests follow a function, `tick` or `begin`.",
            "module M example { true }",
            "module M fn f() {} example { f() }", "owner"),
        new("X001", "Call `property(...)` after its `property` block.",
            "module M fn f() {} example { property(x = 1) }",
            "module M fn f() {} property(x: u8) { true } example { property(x = 1) }", "property"),
        new("X001", "Use one assertion per line or combine conditions with `and`.",
            "module M fn f() {} example { true 1u8 == 1 }",
            "module M fn f() {} example { true and 1u8 == 1 }", "line"),
        new("X001", "Use a condition, assignment, void call, `let` or `for` in a test.",
            "module M fn f() {} example { var x = 0u8 }",
            "module M fn f() {} example { let x = 0u8 }", "statement"),
        new("X002", "Examples, `property` and `workload` run only simulation code: no host, raw, foreign or cell access.",
            """
            raw module Far
            cell box
            fn far() -> ptr { return address(box) }
            example { far() == null }
            """,
            """
            raw module Far
            cell box
            fn far() -> ptr { return address(box) }
            fn near(n: u32 in 0..10) -> u32 { return n + 1 }
            example { near(n = 1) == 2 }
            """),
        new("X003", "`property` draws numbers, vectors, booleans, enums, structs of them and read-only views of all these; build other values inside it.",
            """
            raw module Far
            fn same(p: ptr) -> ptr { return p }
            property(p: ptr) { same(p = p) == p }
            """,
            """
            raw module Far
            fn same(p: u64) -> u64 { return p }
            property(p: u64) { same(p = p) == p }
            """),
        new("X004", "An `property` or `example` block found a case that does not hold.",
            """
            module Twice
            fn twice(x: i32 in -100..=100) -> i32 { return x * 2 }
            example { twice(x = 2) == 5 }
            """,
            """
            module Twice
            fn twice(x: i32 in -100..=100) -> i32 { return x * 2 }
            example { twice(x = 2) == 4 }
            """),
        new("X005", "`stack(State)` in an example runs `begin` only when it reads no owner; give the owner's state and call `begin` yourself.",
            """
            module Keys
            export state { held: u8 = 0 }
            module Ferry
            input keys: Keys
            state { x: u8 = 0 }
            begin { x = keys.held }
            example {
              let own = stack(State)
              own.x == 0
            }
            """,
            """
            module Keys
            export state { held: u8 = 0 }
            module Ferry
            input keys: Keys
            state { x: u8 = 0 }
            begin { x = keys.held }
            example {
              let keys = stack(Keys.State)
              let own = stack(State)
              begin(own = &own, keys = &keys)
              own.x == 0
            }
            """),
        new("X007", "`workload` draws integers, fixed-point numbers, booleans and their vectors; build other values from them.",
            """
            module Halves
            enum Phase { idle busy }
            fn pick(on: Phase) -> u32 { return 0 }
            workload(on: Phase) { pick(on = on) }
            """,
            """
            module Halves
            fn half(x: u32) -> u32 { return x / 2 }
            workload(x: u32 in 0..1000) { half(x = x) }
            """),
        new("X008", "A `workload` block ends by calling the function it follows.",
            """
            module Halves
            fn half(x: u32) -> u32 { return x / 2 }
            workload(x: u32 in 0..1000) { x < 500 }
            """,
            """
            module Halves
            fn half(x: u32) -> u32 { return x / 2 }
            workload(x: u32 in 0..1000) { half(x = x) }
            """),
        new("X009", "A function with more than one `workload` block names each one.",
            """
            module Halves
            fn half(x: u32) -> u32 { return x / 2 }
            workload(x: u32 in 0..1000) { half(x = x) }
            workload(x: u32 in 0..100000) { half(x = x) }
            """,
            """
            module Halves
            fn half(x: u32) -> u32 { return x / 2 }
            workload small(x: u32 in 0..1000) { half(x = x) }
            workload large(x: u32 in 0..100000) { half(x = x) }
            """),
        new("X010", "A `workload` block that rejects more than half its draws represents too few calls to estimate timing.",
            """
            module Halves
            fn half(x: u32) -> u32 { return x / 2 }
            workload(x: u32 in 0..1000) {
              x < 10
              half(x = x)
            }
            """,
            """
            module Halves
            fn half(x: u32) -> u32 { return x / 2 }
            workload(x: u32 in 0..10) { half(x = x) }
            """),
    ];
}
