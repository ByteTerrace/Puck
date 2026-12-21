using Puck.Compiler;

namespace Puck.Laws;

public static partial class FrontLaws {
    const string Lift = """
        module Lift
        struct Lever { dir: fixed64x2 in -1..=1 held: u16 }
        input lever: Lever
        state {
          height: fixed64 = 0
          offset: fixed64 = 0.1
          small: fixed32 = 0
          count: i32 = 0
          on: bool = false
          at: fixed64x2 = (0, 0)
        }
        const stride: fixed64 = 0.01
        const primes: [u32; 3] = [2, 3, 5]
        struct Pair { a: i32 b: i32 }
        fn twice(x: fixed64) -> fixed64 { return x * 2 }
        fn half(x: float32) -> float32 { return x * 0.5 }
        tick {
          let step = lever.dir.y * stride
          height = clamp(height + step, -1, 1)
        }
        pass paint: graphics(screen, clear = (0, 0, 0, 1)) {
          vertex(i: vertex_index) -> position {
            (corner(i) + (shown(offset), shown(height)), 0, 1)
          }
          fragment -> color0 { (0, 1, 1, 1) }
          draw 3
        }

        world Hall {
          rate 60
          seat pad
          Lift(lever = pad)
          budget { cpu 64 KiB, gpu 1 MiB }
        }

        """;

    const string Stub = """
        raw module Main
        import Math
        cell context
        foreign win64 "kernel32.dll" {
          fn GetTickCount64() -> u64
          fn WriteFile(file: ptr, bytes: ptr, count: u32, written: ptr, overlapped: ptr) -> i32
        }
        foreign win64 {
          fn window(handle: ptr, message: u32) -> i64 { return 0 }
          fn pointer(x: u32) -> u32
        }
        const table: [u32; 4] = [1, 2, 3, 4]
        fn pick(i: u32) -> u32 { return table[i & 3] }
        entry(start: ptr) -> u32 {
          let buffer = stack(64)
          store(u32, buffer, 7)
          var sum: u32 = 0
          for i in 0..4 { sum = wrap(sum + table[i]) }
          while sum > 100 bound 8 { sum = sum / 2 }
          return sum & 255
        }
        module Math
        export fn add(a: u32, b: u32) -> u32 { return wrap(a + b) }

        """;

    const string Desk = """
        module Desk
        struct Seat { name: [u8; 4] score: i64 }
        struct Pair { a: i32 b: i32 }
        state {
          rounds: u32 = 0
          seats: [Seat; 3] = 0
          pair: Pair = Pair(a = 1, b = 2)
        }
        fn raise(seat: &Seat, by: i64) { seat.score = wrap(seat.score + by) }
        export fn run(desk: &State, at: u32) -> i64 {
          let both = desk.pair
          raise(seat = &desk.seats[min(at, 2)], by = i64(both.a))
          desk.rounds = 1
          return desk.seats[0].score
        }

        """;

    // Cross-module types, constants, and functions (spec/lang.md §10).
    const string Kinds = """
        module Main
        import Kinds
        enum Phase { idle busy from working }
        struct Row { phase: Phase shape: Kinds.Shape uses: Kinds.Use size2: u64 from width retired old_size }
        state { row: Row = Row(phase = .idle, shape = Kinds.Shape(side = 1), uses = .read, size2 = 0) count: u32 = 0 }
        export fn run(m: &State, p: &Kinds.Shape) -> u32 {
          p.side = Kinds.most
          m.row.uses = m.row.uses | .write
          match m.row.phase {
            idle { m.row.phase = .busy }
            busy { m.row.phase = .idle }
          }
          if m.row.phase == .busy { m.count = u32(m.row.uses) & 3 }
          return Kinds.grow(s = &p) & Kinds.sizes[1]
        }
        raw module Kinds
        export struct Shape { side: u32 }
        export flags Use: u32 { read = 1 write = 2 }
        export enum Place: u8 { left = 0 right = 1 }
        export const most: u32 = 4
        export const sizes: [u32; 2] = [3, 7]
        export fn grow(s: &Shape) -> u32 { return s.side }

        """;

    const string Waiting = """
        module Doors
        state { stock: u32 in 0..=9 = 9 shut: u32 = 0 items: [u32; 4] }
        script knock(at: u32 in 0..4) {
          if stock == 0 { return }
          let far: u32 = stock
          stock -= 1
          for i in 0..at {
            wait 2 seconds
            if i > 2 { continue }
            wait 1
          }
          shut = sat(shut + far)
          while true { wait 1 if shut > 5 { return } }
        }
        fn each(do: fn(i: u32 in 0..3)) { for i in 0..3 { do(i = i) } }
        fn open(own: &State) { own.knock(at = 1) }
        fn close(own: &State) { own.knock.stop() }
        tick {
          if not knock.running and knock.ticks_left == 0 { knock(at = 2) }
          open(own = &state)
          // more
        }

        """;

    const string Riding = """
        module Lifts
        random noise
        struct Car { floor: u32 = 0 hum: u32 = 0 }
        state {
          cars: [Car; 2]
          any: u32 = 0
        }
        script ride(car: &Car, to: u32 in 0..4) {
          car.hum = next_random(noise)
          wait 2 seconds
          car.floor = to
        }
        tick {
          any = 0
          if any == 1 { cars[1].ride(to = 2) }
        }

        """;

    const string View = "raw module Wrong\nstruct Box { view: [u8] }\nBODY\n";
    static readonly string Node = File.ReadAllText(Path.Combine(Paths.Root, "bootstrap", "Compiler", "fixtures", "node", "node.puck")).ReplaceLineEndings("\n");

    static readonly (string Code, string Base, string From, string To)[] Cases = [
        ("L003", View, "BODY", "const x = 'a\nconst y = 1\nfn f() -> u8 { return y }"),
        // Scripts. A fact about state does not outlive a `wait`, not even of a field that the script never writes.
        ("R001", Waiting, "  shut = sat(shut + far)", "  if shut > 5 { return }\n  wait 1\n  shut += 1"), ("R001", Waiting, "  stock -= 1", "  wait 1\n  stock -= 1"),
        ("R011", Waiting, "  shut = sat(shut + far)", "  if shut > 3 { return }\n  items[shut] = 1\n  wait 1\n  items[shut] = 0"),
        ("N011", Riding, "cars[1].ride(to = 2)", "let car = cars[1]\n    car.ride(to = 2)"), ("N009", Riding, "cars[1].ride(to = 2)", "ride(to = 2)"), ("T026", Riding, "cars: [Car; 2]", "cars: [Car?; 2]"), ("T026", Riding, "cars: [Car; 2]", "cars: Car"), ("T026", Riding, "  cars: [Car; 2]\n", ""),
        ("T026", Riding, "car: &Car", "car: &State"), ("N002", Riding, "floor: u32 = 0", "ride: u32 = 0"), ("E005", Riding, "next_random(noise)", "random_at(noise, 1)"), ("E005", Riding, "[Car; 2]", "[Car; 70000]"),
        ("E016", Riding, "  car.floor = to", "  cars[0].ride(to = 1)\n  car.floor = to"), ("A013", Riding, "  wait 2 seconds", "  let other = &cars[0]\n  wait 2 seconds\n  other.floor = 1"),
        ("A013", Waiting, "let far: u32 = stock", "let far = stock"), ("A013", Waiting, "let far: u32 = stock", "let far: u32 = stock\n  let v = &items\n  wait 1\n  v[0] = 0"),
        ("A013", Waiting, "for i in 0..at", "for i in 0..u64(at)"),
        ("A013", View, "BODY", "struct Span { low: u32 high: u32 } where low < high\nstate { met: u32 = 0 }\nscript kept() {\n  let k: Span = Span(low = 1, high = 2)\n  wait 1\n  met = k.high\n}\nbegin { kept() }"),
        ("T047", View, "BODY", "struct Span { low: u32 high: u32 } where low < high\nstate { met: u32 = 0 }\nscript kept(k: Span) {\n  met = k.high\n  wait 1\n}\nbegin { kept(k = Span()) }"),
        ("A003", View, "BODY", "struct Span { low: u32 high: u32 } where low < high\nstate { met: [Span; 3] }"),
        // A seat that gives no command gives zeros.
        ("T009", View, "BODY", "struct Span { low: u32 = 0 high: u32 = 1 } where low < high\ninput aim: Span\nstate { met: u32 = 0 }\ntick { met = aim.low }"),
        // What a struct says holds of its start values wherever it begins with them, and after a write of one lane.
        ("R021", View, "BODY", "struct Span { low: u32 = 5 high: u32 } where low <= high\nfn f() -> u32 { let v = stack([Span; 2]) return v[0].high - v[0].low }"),
        ("R021", View, "BODY", "struct Span { low: u32 = 5 high: u32 = 3 row: [u8; 3] } where low <= high\nfn f() -> u32 { let s = stack(Span) return s.high - s.low }"),
        ("R021", View, "BODY", "struct Span { low: u32 = 5 high: u32 = 3 row: [u8; 3] } where low <= high\nfn f(s: &Span) { s = Span() }"),
        ("R021", View, "BODY", "struct Span { low: u32 = 0 high: u32 = 1 } where low < high\nenum Met { full(Span) never }\nfn f() { let v = stack([Met; 2]) v[0] = Met.never }"),
        ("R021", View, "BODY", "struct Ends { of: i32x2 = (0, 0) } where of.x <= of.y\nfn f(e: Ends, to: i32) -> Ends { var c = e c.of.x = to return c }"),
        ("R021", View, "BODY", "struct Span { low: u32 = 0 high: u32 = 0 } where low <= high\nfn f(s: &Span) { s.low = 9 }"),
        // A state is started over where it lies, and only by its own name.
        ("N001", Waiting, "  stock -= 1", "  let s = State()"), ("N001", Waiting, "  stock -= 1", "  own = State()"), ("T001", Waiting, "  stock -= 1", "  stock = State()"),
        ("N011", Waiting, "  stock -= 1", "  state = State(knock = 1)"),
        ("R021", View, "BODY", "struct Bounds { least: fixed64x2 greatest: fixed64x2 } where all(least <= greatest)\nfn f(b: &Bounds, to: fixed64) { if to <= b.greatest.y { b.least.x = to } }"),
        ("E015", Waiting, "own.knock(at = 1)", "wait 1"), ("E015", Waiting, "  // more", "  wait until shut > 1"), ("E015", Waiting, "let far: u32 = stock", "let far: u32 = stock - 1 else { wait 1 return }"),
        ("E015", Waiting, "  shut = sat(shut + far)\n", "  each(do = (i) { shut = i wait 1 })\n  shut = sat(shut + far)\n"),
        ("R020", Waiting, "script knock(at: u32 in 0..4)", "script knock(at: u32 in 0..4) where at > 1"), ("T047", Waiting, "script knock(at: u32 in 0..4)", "script knock(at: u32 in 0..4) where at > 5"),
        ("E016", Waiting, "  shut = sat", "  knock.stop()\n  shut = sat"), ("E016", Waiting, "  shut = sat", "  close(own = &state)\n  shut = sat"),
        ("R009", Waiting, "while true { wait 1 if", "while true { if shut == 3 { continue } wait 1 if"), ("R009", Waiting, "while true { wait 1 if", "while shut < 9 { if shut == 3 { wait 1 } if"),
        ("T022", Waiting, "  // more", "  let r = knock(at = 1)\n  shut = r"), ("N010", Waiting, "knock.ticks_left == 0", "knock.lefts == 0"), ("N011", Waiting, "  // more", "  knock.due = 3"),
        ("N009", Waiting, "own.knock.stop()", "knock.stop()"), ("N009", Waiting, "own.knock(at = 1)", "own.shut = own.knock.ticks_left"), ("N011", Waiting, "  // more", "  knock = 3"), ("T011", Waiting, "  // more", "  let k = knock"),
        ("T011", Waiting, "at: u32 in 0..4", "at: [u32]"), ("T033", Waiting, "knock(at = 2)", "knock(2)"), ("T018", Waiting, "knock(at = 2)", "knock()"), ("N002", Waiting, "script knock", "script open() { wait 1 }\nscript knock"),
        ("L003", View, "BODY", "const x = '\\"),
        ("L008", View, "BODY", "const x = '\\\"'"),
        ("L008", View, "BODY", "fn f() -> [u8] { return \"don\\'t\" }"),
        ("L009", View, "BODY", "fn f() -> [u8] { return 'é' }"),
        ("L009", View, "BODY", "fn f() -> [u8] { return '\\u{80}' }"),
        ("L010", View, "BODY", "fn f() -> [u8] { return '' }"),
        ("L010", View, "BODY", "fn f() -> [u8] { return 'abc' }"),
        ("L011", View, "BODY", "const x = '\t'"),
        // A constant holds a text to read, never a view to write.
        ("T015", View, "BODY", "const name: &[u8] = \"ferry\""),
        // An exported table says its type; views compare whole only where their elements have no gaps.
        ("S001", View, "BODY", "export const all = [3, 5, 9]"),
        ("T011", View, "BODY", "struct Gap { a: u8 b: u32 }\nfn f(a: [Gap], b: [Gap]) -> bool { return a == b }"),
        ("L002", View, "BODY", "const x: u8 = '0'u8"),
        ("T039", View, "BODY", "fn f() -> u8 { return ~'0' }"),
        ("T041", View, "BODY", "fn f(a: T) -> T where T in integer { return a }\nfn g() { let x = f(a = '0') }"),
        ("R002", View, "BODY", "fn f(x: fixed64) -> fixed64 { if x <= from_raw(1) * 0.5 { return 1 / x } return 0 }"),
        ("R002", View, "BODY", "fn f(x: fixed64, y: fixed64) -> fixed64 { if x == y * 0.5 + 0.5 * y { return 1 / x } return 0 }"),
        ("R002", View, "BODY", "fn f() -> fixed64 { return 1 / (from_raw(1) * 0.5) }"),
        ("R016", View, "BODY", "fn f(x: fixed64) -> fixed64 { return x * x * x * x * x }"),
        ("R011", View, "BODY", "fn f(v: [u8; 256], i: u32 in 0..256) -> u8 { return if i % 16 < 15 then v[i + 2] else 0 }"),
        ("R011", View, "BODY", "fn f(v: [u8; 16], a: u32 in 0..16, b: u32 in 0..16) -> u8 { return if a + b < 16 then v[a + b + 1] else 0 }"),
        ("T036", View, "BODY", "state { a: u32 = 0 } fn run(own: &State, do: fn(i: u32)) { do(i = own.a) } tick { run(own = &state, do = (i) { a = i }) }"),
        ("T036", View, "BODY", "fn run(do: fn(i: u32) -> u32) -> u32 { return do(i = 1) } fn f() -> u32 { var x: u32 = 0 return x + run(do = (i) { x = i i }) }"),
        ("R001", View, "BODY", "fn f(v: [u8; 256], x: u32 in 0..16, y: u32 in 0..16) -> u8 { return if v[y * 16 + x] >= 4 then v[x * 16 + y] - 4 else 0 }"),
        ("T032", View, "BODY", "fn f(v: [u8; 256], i: u32 in 0..256) -> u8 { return v[i] else 0 }"),
        ("T001", View, "BODY", "fn f(b: i32 in 0..9) -> i32 { var n: i32 = 0 for i in 0..2 { let m = b + i n = m } return n }"),
        ("R001", View, "BODY", "fn f(a: u64) -> u32 { return a }"), ("R001", View, "BODY", "fn f(a: i32) -> u8 { return max(a - 5, 0) }"), ("R015", View, "BODY", "fn t(i: i32 in 0..2) -> i32 { return i } fn f(n: u32 in 0..9) -> i32 { return t(i = n) }"),
        ("T016", View, "BODY", "const cave: [[u8; 4]; 2] = [\"####\", \"#.#\"]"), ("T016", View, "BODY", "const cave: [[u8; 4]; 2] = [\"####\", \"#..##\"]"),
        ("T016", View, "BODY", "const cave: [u32] = []"), ("T015", View, "BODY", "const cave: [u32] = 5"), ("T016", View, "BODY", "const cave: [[u8; 2]; 2] = [[1, 2]]"), ("T016", View, "BODY", "const cave: [[i32; 2]; 1] = [\"ab\"]"), ("T016", View, "BODY", "state { map: [[u8; 2]; 2] = [\"ab\", \"c\"] }"),
        ("T001", View, "BODY", "const cave: [[u8; 2]; 1] = [\"ab\"]\nstate { map: [[u8; 3]; 1] = cave }"),
        ("R015", View, "BODY", "struct Sum { n: u32 in 0..=8 } fn f(h: [bool; 8]) { var s = Sum(n = 0) for i in 0..8 { s.n += 1 if h[i] { s = Sum(n = 7) } } }"),
        ("R016", View, "BODY", "fn f(x: fixed64) -> fixed64 { return x * (x * x * x * x) }"),
        ("R016", View, "BODY", "fn f(x: fixed64) -> fixed64 { return x * x * x * 100000000000000 * 100000000000000 * 100000000000000 * 100000000000000 }"),
        ("R016", View, "BODY", "fn f(x: fixed64) -> fixed64 { return x * 0.1234567891 }"),
        ("R016", View, "BODY", "fn f(u: unit64, v: unit64, w: unit64, z: unit64, y: unit64) -> i64 { return floor(u * v * w * z * y * 0.01) }"),
        ("R017", View, "BODY", "fn f(e: fixed64) -> bool { let x = e * 0.5 return x == e * 0.5 }"),
        ("R017", View, "BODY", "fn f(e: fixed64) -> bool { let half: fixed64 = 0.5 return e / (half * 6) == e * 0.5 }"),
        ("R017", View, "BODY", "fn f(v: unit64x2) -> bool { return v.x * v.y != v.x }"),
        ("R017", View, "BODY", "fn f(x: fixed64, y: fixed64) -> bool { return x + y != from_raw(1) * 0.5 }"),
        ("R017", View, "BODY", "fn f(x: fixed64) -> bool { return x * 3 == 0.1 }"),
        ("R017", View, "BODY", "fn f(p: fixed64x2, q: fixed64x2) -> bool { return p == q * 0.5 }"),
        ("R017", View, "BODY", "fn f(p: fixed64x2, q: fixed64x2) -> bool { return any(p + q == (0, 0.1)) }"),
        ("R017", View, "BODY", "fn f(x: fixed64, y: fixed64) -> bool { return x == y * 0.25 + 0.25 * y }"),
        ("T002", View, "BODY", "fn f(a: T) -> T where T in integer { return if a > 30 then max(a, 300) else 0 }"),
        ("R001", View, "BODY", "fn f(a: T) -> T where T in unsigned { return a + 1 }"),
        ("T005", View, "BODY", "fn f(a: T, b: fixed32) -> T where T in fractional { return a * b }"),
        ("T039", View, "BODY", "fn f(a: T) -> T where T in fractional { let k = sqrt(max(1, 0)) return a * k }"),
        ("T039", View, "BODY", "fn f(a: fixed64) -> fixed64 { let k = sqrt(max(1, 0)) return a * k }"),
        ("T040", View, "BODY", "fn f(a: T) -> T where T in numeral { return a }"),
        ("T040", View, "BODY", "fn f(a: T) -> T where T in u8, integer { return a }"),
        ("T040", View, "BODY", "fn f(a: T) -> wide(T) where T in unsigned { return wide(T)(a) }"),
        ("T040", View, "BODY", "fn f(a: unsigned(T)) -> u32 where T in i32, u32 { return 1 }"),
        ("T040", View, "BODY", "fn f(a: u32) -> u32 where T in integer { return a }"),
        ("T040", View, "BODY", "export fn f(a: T) -> T where T in integer { return a }"),
        ("T041", View, "BODY", "fn f(a: T) -> T where T in integer { return a }\nexport fn g() -> u32 { let x = f(a = 5) return 1 }"),
        ("T041", View, "BODY", "fn f(a: u32 in 0..8) -> T where T in integer { return T(a) }\nexport fn g() -> u32 { let x = f(a = 5) return 1 }"),
        ("T041", View, "BODY", "fn f(a: T) -> T where T in integer { return a }\nexport fn g(x: fixed64) -> u32 { let y = f(a = x) return 1 }"),
        // An integer compared with `fixed64` lanes uses whole numbers: `all(v <= n)` with `n <= 10` only proves `v <= 10`.
        ("R015", View, "BODY", "export fn bad(v: fixed64x2 in 0..=100, n: i32 in 0..=10) -> fixed64x2 in 0..=1 { if all(v <= n) { return v } return (0, 0) }"),
        // `wrap` stops at `abs`, `min`, `max`, `clamp`, and calls; `sat` holds one operation with fitting operands; formulas allow 9 digits.
        ("R001", View, "BODY", "fn f(a: u128, b: u128) -> u128 { return wrap((a * b) / 3) }"),
        ("R001", View, "BODY", "export fn g(x: i8) -> i8 { return sat(x * x + 1) }"),
        ("R016", View, "BODY", "export fn g(q: fixed64) -> bool { return q * 2 < 0.1234567891 }"),
        // Calls never broadcast a scalar to a vector (even when `N` is open); `fixed64x3(r)` broadcasts from a scalar.
        ("T041", View, "BODY", "fn within(a: TxN, b: TxN, r: T) -> bool where T in fractional, N in 2..=4 { return sum((a - b) * (a - b)) <= r * r }\nexport fn g(p: fixed64x3, r: fixed64 in 0..=1) -> bool { return within(a = p, b = r, r = r) }"),
        ("T001", View, "BODY", "fn within3(a: fixed64x3, b: fixed64x3, r: fixed64) -> bool { return a.x - b.x <= r }\nexport fn g(p: fixed64x3, r: fixed64) -> bool { return within3(a = p, b = r, r = r) }"),
        ("T001", View, "BODY", "export fn g(p: fixed64x3) -> fixed64x3 { return fixed64x3(p) }"),
        // Structs parameterized by `N` require an explicit lane count within the `where` bound and no other generic parameters.
        ("T040", View, "BODY", "struct B { v: fixed64xN } where N in 2..=3\nexport fn f(b: B) -> fixed64 { return 1 }"),
        ("T040", View, "BODY", "struct B { v: fixed64xN } where N in 2..=3\nexport fn f(b: B(4)) -> fixed64 { return 1 }"),
        ("T040", View, "BODY", "struct B { v: fixed64x2 } where N in 2..=3\nexport fn f(b: B(2)) -> fixed64 { return b.v.x }"),
        ("T040", View, "BODY", "struct B { v: fixed64x2 }\nexport fn f(b: B(2)) -> fixed64 { return b.v.x }"),
        ("T040", View, "BODY", "struct B { v: fixed64xN } where T in fractional, N in 2..=3\nexport fn f(b: B(2)) -> fixed64 { return b.v.x }"),
        ("T041", View, "BODY", "struct B { v: fixed64xN = fixed64xN(0) } where N in 2..=3\nexport fn f() -> fixed64 { let b = B() return 1 }"),
        ("T041", View, "BODY", "fn f(a: u32xN, b: u32xN) -> u32xN where N in 2..=3 { return a ^ b }\nexport fn g(x: u32, y: u32) -> u32x2 { return f(a = x, b = y) }"),
        ("T001", View, "BODY", "fn f(a: u32xN, b: u32xN) -> u32xN where N in 1..=4 { return a ^ b }\nexport fn g(x: u32) -> u32x2 { return f(a = x, b = 1) }"),
        ("T001", View, "BODY", "fn f(a: T, b: T) -> T where T in integer { return min(a, b) }\nexport fn g(x: u32, y: u8) -> u32 { return f(a = x, b = y) }"),
        ("E004", View, "BODY", "fn f(a: T) -> T where T in integer { return f(a = a) }"),
        // The depth has to get smaller with each call, by a proof that fails for the same depth again, and in each function of a cycle.
        ("E004", View, "BODY", "fn f(n: u32 in 0..=20) -> u32 depth n + 1 { return if n == 0 then 0 else f(n = n) }"),
        ("E004", View, "BODY", "fn f(n: u32 in 0..=20, m: u32 in 0..=20) -> u32 depth n + 1 { return if n < m then 0 else f(n = n - m, m = m) }"),
        ("E004", View, "BODY", "fn f(n: u32 in 0..=20) -> u32 depth n + 1 { return if n == 0 then 0 else g(n = n - 1) } fn g(n: u32 in 0..=20) -> u32 depth n + 1 { return f(n = n) }"),
        ("E004", View, "BODY", "fn f(n: u32 in 0..=20) -> u32 depth n + 1 { return if n == 0 then 0 else g(n = n - 1) } fn g(n: u32 in 0..=20) -> u32 { return f(n = n) }"),
        ("E004", View, "BODY", "fn each(do: fn(i: u32)) { do(i = 1) } fn f(n: u32) -> u32 depth 9 bound 99 { var x: u32 = 0 each(do = (i) { x = f(n = i) }) return x }"),
        ("E004", View, "BODY", "fn f(do: fn(i: u32)) depth 9 { f(do = (i) { do(i = 1) }) }"),
        ("E004", View, "BODY", "struct Two { a: T b: T } where T in any fn f(x: T) depth 9 where T in any { f(x = Two(a = x, b = x)) }"),
        ("E003", View, "BODY", "fn f(n: i32 in 0..=4) -> float32 depth n + 1 { return if n == 0 then 0 else f(n = n - 1) + exp(1.0) }"),
        ("E017", View, "BODY", "fn f(n: u32 in 0..=20) -> u32 depth n { return if n == 0 then 0 else f(n = n - 1) }"),
        ("E017", View, "BODY", "fn f(n: u32) -> u32 depth n + 1 { return if n == 0 then 0 else f(n = n - 1) }"),
        ("E017", View, "BODY", "fn f(n: u32 in 0..=20) -> u32 depth n * n + 1 { return if n == 0 then 0 else f(n = n - 1) }"),
        ("E017", View, "BODY", "fn f(n: u32) -> u32 depth 70000 { return if n == 0 then 0 else f(n = n - 1) }"),
        ("E017", View, "BODY", "fn f(n: u32) -> u32 depth 40 { return if n == 0 then 0 else wrap(f(n = n / 2) + f(n = n / 3)) }"),
        ("E017", View, "BODY", "fn f(n: u32) -> u32 depth 9 bound 99 { return if n == 0 then 0 else g(n = n / 2) } fn g(n: u32) -> u32 depth 9 { return f(n = n) }"),
        ("R008", View, "BODY", "fn f(n: u32) -> u32 depth 9 bound 0 { return if n == 0 then 0 else f(n = n / 2) }"),
        ("T032", View, "BODY", "fn g(n: u32) {} fn f(n: u32) { g(n = n) else { return } }"),
        ("R015", View, "BODY", "fn slot(x: u32) -> u32 in 0..8 { return x }"),
        ("R015", View, "BODY", "fn f() { let end: u32 in 0..8 = 8 }"),
        ("T022", View, "BODY", "fn one() -> u32 { return 1 } fn f() { one() }"),
        ("R015", View, "BODY", "fn left(a: u32, b: u32 in 1..) -> u32 in 0..b { return a % b + 1 }"),
        ("R015", View, "BODY", "fn left(a: u32, b: u32 in 1..) -> u32 in 0..b { return max(a % b, a) }"),
        ("T035", View, "BODY", "fn f(x: u32, n: u64) -> u32 in 0..n { return 0 }"),
        ("R015", View, "BODY", "fn f(x: fixed64) { var v: fixed64x2 in -1..=1 = (0, 0) v.y = x }"),
        ("R015", View, "BODY", "fn angle(x: unit64) -> unit64 in 0..1 { return x }"),
        ("R015", View, "BODY", "fn fade(t: fixed64 in 0..=1) -> fixed64 in 0..=1 { return t * t * t * (t * (t * 6 - 15) + 11) }"),
        ("R015", View, "BODY", "fn f(x: fixed64 in -0.1..=1.2) { let y: fixed64 in 0..=1 = x }"),
        ("R015", View, "BODY", "fn f(x: fixed64 in 0..=1) -> fixed64 in 0..1 { return x }"),
        ("R015", View, "BODY", "fn take(v: i32x2 in -4..4) { } fn f(x: i64x2) { take(v = i32(clamp(x))) }"),
        ("R015", View, "BODY", "struct Dot { at: fixed64x2 in -1..=1 } fn f(v: fixed64x2) { let p = Dot(at = v * 2) }"),
        ("R015", View, "BODY", "fn f(v: u64x4) -> u64x4 in 0..=9 { return v }"),
        ("R015", View, "BODY", "fn f(v: fixed64x2) -> fixed64x2 in 0..=1 { let p: fixed64x2 in 0..=1 = (clamp(v.x), clamp(v.y)) return v }"),
        ("R015", View, "BODY", "fn f() -> u8 in 0..10 { return u8(clamp(256)) }"),
        ("R015", View, "BODY", "fn f(x: u64, end: u64) -> u64 in 0..=end { return x }"),
        ("R015", View, "BODY", "fn f(x: u64, v: [u8]) -> u64 in 0..length(v)? { if length(v) == 0 { return none } return x }"),
        ("R015", View, "BODY", "fn f() -> u8x2 in 0..8 { return u8(clamp((257, -10))) }"),
        ("R015", View, "BODY", "fn f(x: u64x4) -> u32x4 in 0..8 { return u32(clamp(x)) }"),
        ("R002", View, "BODY", "fn zero(n: i32) -> i32 { if n == 0 { return 0 } let d: i32 in -10..=0 = clamp(n) return 1 / d }"),
        ("R001", View, "BODY", "fn f(a: i32x2, b: i32x2) -> bool { return all((abs(a) + a) > wrap(max(a * b, a))) }"), ("R001", View, "BODY", "fn f(a: i32x2) -> i32x2 { return abs(a) }"),
        ("T001", View, "BODY", "fn f(n: u32) -> float32 { return n * 0.5 }"), ("T001", View, "BODY", "fn f(n: u32 in 0..9) -> float32 { return n / 3 * 0.5 }"), ("T001", View, "BODY", "fn f(n: i32 in 0..=16777217) -> float32 { return n }"),
        ("A003", View, "BODY", "struct Card { rank: u32 in 1..=13 } fn f() -> u64 { let deck = stack([Card; 4]) return length(deck) }"),
        ("R008", View, "BODY", "fn f(v: [u32]) -> u64 { let room = stack([u32; length(v)]) return length(room) }"),
        ("R006", View, "BODY", "fn f(y: i32, mid: i32 in -9..=9) -> i32 { return clamp(y, mid + 1, mid) }"),
        ("R006", View, "BODY", "fn f(x: i32x2) -> i32x2 { return clamp(x, (1, 0), (0, 1)) }"),
        ("R018", View, "BODY", "fn f(x: fixed64) -> fixed64 { return clamp(x) }"),
        ("R018", View, "BODY", "fn f() { let n = clamp(3) + 1 }"),
        ("R018", View, "BODY", "fn f(x: i32) { let n = clamp(x) }"),
        ("R018", View, "BODY", "fn f(x: fixed64) -> fixed64 in 0..=1 { return clamp(x) * 0 }"),
        ("R001", View, "BODY", "fn left(n: u32) -> u32 { return n - 1 }"),
        ("R001", View, "BODY", "fn f(n: i32) -> i32 { return abs(n) }"),
        ("R001", View, "BODY", "fn f(x: fixed64) -> unit64 { return unit64(x * 2) }"),
        ("A003", View, "BODY", "fn f() { let a = stack([u8 in 1..8; 4]) }"),
        ("T001", View, "BODY", "fn put(a: &[u8]) { } fn f(a: &[u8 in 0..8]) { put(a = a) }"),
        ("E012", Desk, "fn raise", "fn read(p: ptr) -> u32 { return load(u32, p) } fn raise"),
        ("E012", Desk, "fn raise", "fn write(p: ptr) { store(u32, p, 1) } fn raise"),
        ("E012", Desk, "fn raise", "fn next(p: ptr) -> ptr { return p + 4 } fn raise"),
        ("E012", Desk, "fn raise", "fn pass_on(p: ptr) -> ptr { return p } fn raise"),
        ("E012", Desk, "fn raise", "fn use(p: ptr) { } fn f(p: ptr) { use(p = p) } fn raise"),
        ("E012", Desk, "fn raise", "fn take(s: &Seat) -> ptr { return address(s.score) } fn raise"),
        ("E012", Desk, "fn raise", "cell context fn raise"),
        ("E012", Desk, "fn raise", "fn use(p: ptr) { } fn f(s: &Seat) { use(p = &s) } fn raise"),
        ("E012", Desk, "module Desk", "interface System platform { fn start() node } module Platform implements System export fn start() { } module Desk"),
        ("E012", Desk, "fn raise", "fn ring(p: ptr) -> u32 { return atomic_exchange(u32, p, 1) } fn raise"),
        ("E012", Desk, "fn raise", "fn view(p: ptr) -> [u8] { return view_from_pointer([u8], p, 4) } fn raise"),
        ("E012", Desk, "fn raise", "foreign puck { fn run() -> u32 } fn raise"),
        ("N005", Stub, "foreign win64 {", "foreign puck \"os\" {"),
        ("E008", Stub, "foreign win64 {\n  fn window", "foreign c {\n  fn window"),
        ("T012", Stub, "fn pointer(x: u32)", "} foreign puck { fn pointer(x: u32, ...)"),
        ("L001", Lift, "height + step", "height ! step"), ("L002", Lift, "0.01", "0.01f"), ("L002", Lift, "rate 60", "rate 60u32"), ("T039", Lift, "height = clamp", "let same = 0.1 + 0.2 == 0.3 height = clamp"), ("T039", Lift, "height = clamp", "let way = (0, 1) height = clamp"), ("T001", Lift, "0.01", "0.01unit64"), ("L003", Stub, "\"kernel32.dll\"", "\"kernel32.dll"),
        ("S001", Lift, "offset: fixed64 = 0.1", "offset fixed64 = 0.1"), ("S002", Lift, "  on: bool", "  ) on: bool"), ("S003", Lift, "const stride", "const if"),
        ("S004", Lift, "state {", "stat {"), ("S004", Lift, "module Lift\n", ""), ("S005", Stub, " bound 8", ""), ("S006", Lift, "x * 2 }", $"{new string('(', 300)}x{new string(')', 300)} }}"),
        ("S007", Lift, "height = clamp", "on = on && true height = clamp"), ("S008", Lift, "height = clamp", "on = 0 < count < 3 height = clamp"),
        ("N001", Lift, "height + step", "hieght + step"), ("N001", Lift, "offset: fixed64", "offset: fixd"), ("N001", Lift, "clamp(", "clam("), ("N002", Lift, "offset: fixed64", "height: fixed64"), ("N002", Lift, "fn twice(x: fixed64)", "export fn tick() { }\n        fn twice(x: fixed64)"),
        ("N003", Lift, "pass paint", "tick { }\npass paint"), ("N004", Stub, "import Math", "import Mth"), ("N005", Stub, "foreign win64 {", "foreign win32 {"), ("N006", Lift, "= 0.01", "= stride"),
        ("N007", Lift, "height + step", "old.height + step"), ("N008", Lift, "height + step", "height + twice"), ("N009", Lift, "return x * 2", "return height * 2"), ("N010", Lift, "lever.dir", "lever.dirr"),
        ("N011", Lift, "height = clamp", "step = 0 height = clamp"), ("N011", Lift, "height = clamp", "lever.held = 0 height = clamp"), ("N012", Lift, "  draw 3\n", ""), ("N013", Stub, "module Math\n", "module Math\nimport Main\n"),
        ("T001", Lift, "height = clamp", "count = height height = clamp"), ("T002", Lift, "count: i32 = 0", "count: i32 = 3000000000"), ("T002", Lift, "small: fixed32 = 0", "small: fixed32 = 40000"), ("T003", Lift, "count: i32 = 0", "count: i32 = 1.5"),
        ("T004", Lift, "at: fixed64x2 = (0, 0)", "at: fixed64x2 = (0, 0, 0)"), ("T005", Lift, "height = clamp", "small = small + step height = clamp"), ("T006", Lift, "height + step", "height + on"), ("T007", Lift, "height = clamp", "on = at < at height = clamp"),
        ("T033", Lift, "height + step", "height + twice(step)"), ("T033", Lift, "height + step", "height + twice(y = step)"), ("T033", Lift, "height + step", "height + max(a = step, b = 0)"),
        ("T033", Desk, "raise(seat = &desk.seats[min(at, 2)], by = i64(both.a))", "raise(by = i64(both.a), seat = &desk.seats[min(at, 2)])"), ("N002", Stub, "fn pointer(x: u32)", "fn pointer(at: u32)"),
        ("T008", Lift, "count: i32 = 0", "count: ptr = 0"), ("T009", Lift, "input lever: Lever", "input lever: [u8; 3]"), ("S002", Lift, "seat pad", "seat pad: Lever"), ("T010", Lift, "{ a: i32 b: i32 }", "{ }"),
        ("T001", Stub, "return sum & 255", "return u32(mul_wide(sum, 2) & 255)"), ("T001", Stub, "return sum & 255", "return u32(add_carry(a = 1, b = 2, carry = 1).sum & 255)"),
        ("T011", Lift, "height = clamp", "count = primes height = clamp"), ("T012", Stub, "message: u32", "message: fixed64x2"), ("N001", Lift, "at: fixed64x2 =", "at: vec2 ="), ("T014", Lift, "count: i32 = 0", "count: pool = 0"),
        ("T015", Lift, "const stride: fixed64 = 0.01", "const stride: ptr = 0.01"), ("T016", Lift, "[2, 3, 5]", "[2, 3]"), ("T016", Lift, "[2, 3, 5]", "(2, 3, 5)"), ("S010", Lift, "height + step", "height + (if on or on and on then step else 0)"), ("T018", Lift, ", -1, 1)\n", ", -1)\n"),
        ("T019", Stub, "return sum & 255", "return abs(sum) & 255"), ("T020", Lift, "height + step", "height[0] + step"), ("T021", Lift, "height = clamp", "let p = Pair(a = 1) height = clamp"), ("T022", Lift, "height = clamp", "height height = clamp"), ("T022", Lift, "{ return x * 2 }", "{ x * 2 }"), ("T022", Stub, "sum = wrap(sum + table[i]) }", "sum = wrap(sum + table[i]) sum }"),
        ("T024", Stub, "store(u32, buffer, 7)", "store(u32, buffer, 7) atomic_exchange(i32, buffer, 7)"), ("T018", Stub, "store(u32, buffer, 7)", "store(u32, buffer, 7) atomic_compare_exchange(u32, buffer, 7)"),
        ("T027", Kinds, "enum Place: u8", "enum Place: fixed64"), ("T027", Kinds, "flags Use: u32", "flags Use: u128"), ("T028", Kinds, "right = 1", "right = 0"), ("T028", Kinds, "{ idle busy", "{ idle = 0 busy"), ("T028", Kinds, "write = 2", "write = 1"), ("A003", Kinds, "right = 1", "right"), ("T010", Kinds, "{ left = 0 right = 1 }", "{ }"),
        ("T002", Kinds, "right = 1", "right = 256"), ("N002", Kinds, "right = 1", "left = 1"), ("F001", Kinds, "from working", "from idle"), ("F002", Kinds, "from working", "from working retired gone"),
        ("F001", Kinds, "from width", "from phase"), ("F002", Kinds, "retired old_size", "retired shape"), ("N006", Kinds, "size2: u64 from", "again: Row size2: u64 from"), ("N006", Kinds, "right = 1", "right = u8(Place.left) + 1"),
        ("T029", Kinds, "export struct Shape", "struct Inner { x: u32 }\nexport struct Wrap { inner: [Inner; 2] }\nexport struct Shape"), ("T029", Kinds, "export fn grow(s: &Shape) -> u32", "enum Tone { low }\nexport fn tone() -> Tone { return .low }\nexport fn grow(s: &Shape) -> u32"),
        ("T029", Kinds, "export const most", "enum Tone { low }\nexport const tone: Tone = .low\nexport const most"),
        ("T030", Kinds, "match m.row.phase {", "match m.count { idle { } }\n  match m.row.phase {"), ("T030", Kinds, "match m.row.phase {", "match m.row.uses { read { } }\n  match m.row.phase {"), ("A010", Kinds, "    busy { m.row.phase = .idle }\n", ""), ("N010", Kinds, "    busy {", "    bussy {"), ("N002", Kinds, "    busy {", "    idle { } busy {"), ("A012", Kinds, "    busy {", "    else { } busy {"),
        ("N001", Kinds, "import Kinds\n", ""), ("N010", Kinds, "&Kinds.Shape)", "&Kinds.Shpe)"), ("N010", Kinds, "Kinds.most", "Kinds.mots"), ("N010", Kinds, ".busy }", ".bsy }"), ("N008", Kinds, "Kinds.most", "Kinds.Shape"), ("N008", Kinds, "Kinds.most", "Kinds.grow"), ("N008", Kinds, "Kinds.most", "Kinds.most()"), ("T011", Kinds, "Kinds.most", "Kinds.sizes"), ("R005", Kinds, "sizes[1]", "sizes[2]"),
        ("N001", Kinds, "&Kinds.Shape)", "&Kind.Shape)"), ("T001", Kinds, "Kinds.grow(s = &p)", "Kinds.grow(s = &m.row)"), ("E012", Kinds, "Kinds.grow(s = &p)", "Kinds.grow(s = address(p.side))"), ("T001", Kinds, "| .write", "| 2"), ("T001", Kinds, "== .busy", "== 1"), ("T001", Kinds, "== .busy", "== Kinds.Place.left"), ("T007", Kinds, "== .busy", "> .idle"), ("T006", Kinds, "= .busy }", "= .busy + 1 }"),
        ("T037", Kinds, "== .busy", "== Phase.busy"), ("T037", Kinds, "match m.row.phase", "let it = .busy match m.row.phase"), ("T038", Kinds, "== .busy", "== .busy and u32(m.row.phase) == 1"), ("T038", Kinds, "= .busy }", "= Phase(1) }"),
        ("N008", Kinds, "p.side = Kinds.most", "store(Kinds.Shape, address(p), 1) p.side = Kinds.most"), ("T024", Kinds, "p.side = Kinds.most", "atomic_add(Phase, address(p), .busy) p.side = Kinds.most"), ("S001", Kinds, "match m.row.phase {", "match m.row.phase"), ("S003", Kinds, "const most", "const match"), ("S002", Kinds, "read = 1 write", "read = 1, write"),
        ("W001", Node, "  rate 60\n", ""), ("W002", Node, "rate 60", "rate 11"), ("N002", Node, "node Linux", "node Windows"), ("N003", Node, "  rate 60\n", "  rate 60\n  rate 30\n"), ("N004", Node, "entry sched()", "entry shced()"),
        ("W009", Node, "  os windows\n", ""), ("W009", Node, "os windows", "os window"), ("W010", Node, "  entry sched()\n", ""), ("W010", Node, "entry sched()", "entry os()"),
        ("W010", Node, "boot: ptr) -> u32 {", "boot: ptr, more: u32) -> u32 {"), ("W010", Node, "  entry sched()\n", "  entry sched()\n  watch()\n}\nmodule watch tick { }\nnode Third {\n  os linux\n  rate 60\n  worlds 1\n  retiring 1\n  entry sched()\n"),
        ("W011", Node, "  worlds 16\n", ""), ("W011", Node, "  retiring 2\n", "  retiring 0\n"), ("W006", Node, "scratch 4 MiB, ", ""), ("W006", Node, "  budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }\n", ""),
        ("W007", Node, "staging 32 MiB", "stagnig 32 MiB"), ("W007", Node, "code 16 MiB", "code 16 us @ deck"), ("S004", Node, "retiring 2", "retirng 2"), ("S004", Node, "node Windows", "nod Windows"),
        ("R011", Desk, "min(at, 2)", "at"), ("T011", Desk, "let both = desk.pair", "let both = desk.pair let seat = desk.seats[0]"), ("T011", Desk, "let both = desk.pair", "let both = desk.pair let all = desk.seats"),
        ("N011", Desk, "seat: &Seat", "seat: Seat"), ("R011", Desk, "export fn run", "tick { seats[3].score = 1 }\nexport fn run"), ("A004", Desk, "seats: [Seat; 3] = 0", "seats: [Seat; 3] = 1"),
        ("N011", Desk, "export fn run", "tick { let rows = seats[..] rows[0].score = 1 }\nexport fn run"),
        ("E002", Desk, "export fn run", "tick { let p = address(seats[..]) }\nexport fn run"),
        ("T026", Desk, "raise(seat = &desk.seats[min(at, 2)]", "raise(seat = &both"), ("T026", Desk, "let both = desk.pair", "let both: &Pair = desk.pair"), ("T026", Desk, "rounds: u32 = 0", "rounds: u32 = 0 one: &Pair = 0"), ("T026", Desk, "&desk.seats[min(at, 2)]", "&desk.rounds"),
        ("T001", Desk, "raise(seat = &desk.seats[min(at, 2)]", "raise(seat = desk.seats[min(at, 2)]"), ("T008", Desk, "name: [u8; 4]", "name: [ptr; 4]"), ("T001", Desk, "desk.rounds = 1", "desk = 1"), ("N001", Desk, "&State", "&Stat"),
        ("E001", Lift, "offset: fixed64", "offset: float32"), ("E001", Lift, "let step =", "let step: float32 ="), ("E001", Lift, "height + step", "shown(height) + step"),
        ("T033", Kinds, "uses = .read, size2 = 0", "size2 = 0, uses = .read"), ("T033", Lift, "height = clamp", "let p = Pair(b = 1, a = i32(round(twice(x = step)))) height = clamp"),
        ("X001", Kinds, "export const most", "example { true }\nexport const most"), ("X001", Kinds, "{ return s.side }", "{ return s.side }\nexample { let a = most return }"),
        ("X002", Kinds, "{ return s.side }", "{ return s.side }\ncell box\nfn far() -> ptr { return address(box) }\nexample { far() == null }"),
        ("D001", Kinds, "enum Phase {", "/// What a row does.\nenum Phase {"), ("D002", Kinds, "export fn grow(s:", "/// The side of `t`.\nexport fn grow(s:"),
        ("D002", Kinds, "export fn grow(s:", "/// What `Shape.sid` has, or `s.side`.\nexport fn grow(s:"), ("D003", Kinds, "export const most", "/// As old_size had it.\nexport const most"),
        ("E002", Lift, "height = clamp", "atomic_add(u32, null, 1) height = clamp"), ("E004", Lift, "return x * 2", "return twice(x)"),
        ("E003", Lift, "shown(height)), 0, 1)", "shown(height)), float32((i - 5) % 3), 1)"),
        ("E005", Lift, "(corner(i) + (", "(corner(i) * height + ("), ("E005", Lift, "fn twice(x: fixed64) -> fixed64 { return x * 2 }", "random luck\nfn twice(x: fixed64) -> fixed64 { return x * fixed64(next_random(luck) >> 31) }"),
        ("T042", Lift, "tick {\n  let step", "random luck timeless\ntick {\n  count = i32(next_random(luck) >> 2)\n  let step"),
        ("T042", Lift, "tick {\n  let step", "random luck\ntick {\n  count = i32(next_random(luck) >> 2)\n  on = random_at(luck, 7) > 5\n  let step"),
        ("R019", Lift, "tick {\n  let step", "random luck\ntick {\n  for k in 0..2 { count = i32(random_at(luck, k) >> 2) + i32(random_at(luck, k + 1) >> 2) }\n  let step"),
        ("R019", Lift, "tick {\n  let step", "random luck\ntick {\n  for k in 0..2 { count = i32(random_at(luck, 3) >> 2) }\n  let step"),
        ("E006", Lift, "height = clamp", "let c = corner(0) height = clamp"), ("E007", Lift, "shown(height)", "shown(i)"),
        ("R001", Lift, "height = clamp", "count = count + 1 height = clamp"), ("R002", Lift, "height + step", "height / offset"), ("R003", Lift, "height = clamp", "count = count / (if count == 0 then 1 else count) height = clamp"),
        ("R004", Lift, "height = clamp", "count = count >> count height = clamp"), ("R005", Stub, "table[i & 3]", "table[i]"), ("R006", Lift, "step, -1, 1)", "step, 1, -1)"), ("R007", Lift, "height = clamp", "count = round(offset) height = clamp"),
        ("R008", Lift, "draw 3", "draw 0"), ("R009", Stub, "for i in 0..4 { sum = wrap(sum + table[i]) }", "for i in 0..load(u64, buffer) { sum = wrap(sum + u32(i & 1)) }"),
        ("A001", Lift, "let step = lever.dir.y * stride", "var step: fixed64"), ("A002", Lift, "pass paint", "migrate { height = old.height height = old.height }\npass paint"), ("A003", Lift, "count: i32 = 0", "count: i32"), ("A004", Lift, "= 0.01", "= half(x = 2)"),
        ("A005", Lift, "height = clamp", "break height = clamp"), ("A006", Lift, "return x * 2", "return x * 2 return x"), ("A007", Lift, "{ return x * 2 }", "{ if x > 0 { return x } }"), ("A008", Lift, "let step = lever.dir.y * stride", "var step"),
        ("F001", Lift, "offset: fixed64 = 0.1", "offset: fixed64 = 0.1 from height"), ("F002", Lift, "offset: fixed64 = 0.1", "offset: fixed64 = 0.1 retired height"), ("F003", Lift, "on: bool", $"{new string('a', 70)}: bool"),
        ("W001", Lift, "  rate 60\n", ""), ("W002", Lift, "rate 60", "rate 11"), ("W003", Lift, "lever = pad", "lever = pda"), ("W004", Lift, "lever = pad", "levre = pad"), ("W005", Lift, "lever = pad", ""),
        ("W006", Lift, "  budget { cpu 64 KiB, gpu 1 MiB }\n", ""), ("W007", Lift, "64 KiB", "64 kilobytes"),
        ("T034", Stub, "module Math\n", "module Math\nfn f(a: u64x4, b: u64x4) -> u64x4 { return wrap(a * (b >> 32)) }\n"), ("T034", Stub, "module Math\n", "module Math\nfn f(a: u64x4) -> u64x4 { return wrap(a - (a >> 1)) }\n"),
        ("T034", Lift, "height = clamp", "let four = (u64(1), 2, 3, 4) let most = max(four, (4, 3, 2, 1)) height = clamp"),
        // View diagnostics must report only the expected code.
        // Unprovable or unsound bounds conditions.
        ("R011", View, "BODY", "export fn f(v: [u8], a: u64) -> u8 { if wrap(a + 1) <= length(v) { return v[a] } return 0 }"),
        ("R011", View, "BODY", "export fn f(v: [u8], a: u64, b: u64) -> u8 { if sat(a + 1) <= b and b <= a { return v[999999] } return 0 }"),
        ("R011", View, "BODY", "export fn f(v: [u8], a: u64, x: u32, y: u32) -> u8 { let b = u64(x) let c = u64(y) if a <= b + 9223372036854775808 and b <= c + 9223372036854775808 and c <= length(v) { return v[a] } return 0 }"),  // sum of offsets reaches 2^64
        ("R011", View, "BODY", "export fn f(v: [u8], i: i64) -> u8 { if i >= -1 and i < 4 and length(v) >= 4 { return v[i] } return 0 }"),
        ("R011", View, "BODY", "export fn f(v: [u8], x: i64) -> u8 { if x < 4 and length(v) >= 4 { return v[wrap(u64(x))] } return 0 }"),
        ("R011", View, "BODY", "fn f(v: [u8], p: u64x2) -> u8 { if p.x < length(v) { return v[p.y] } return 0 }"),
        ("R011", View, "BODY", "fn f(r: &Box) -> u8 { if length(r.view) > 0 { return r.view[0] } return 0 }"),  // r.view is re-read and may change between check and index
        ("R011", View, "BODY", "export fn f(v: [u8], i: u64, first: bool) -> u8 { if first { if i >= length(v) { return 0 } } return v[i] }"),
        ("R011", View, "BODY", "export fn f(data: [u8]) -> u8 { var v = data var c: u8 = 0 for i in 0..length(v) bound 100 { c = v[i] v = data[0..0] } return c }"),
        ("R011", View, "BODY", "export fn f(data: [u8]) -> u8 { var v = data var c: u8 = 0 for i in 0..length(v) bound 100 { c = v[i] for j in 0..2 { v = data[0..0] } } return c }"),
        ("R011", View, "BODY", "export fn f(to: &[u8], at: u64, text: [u8]) { if at <= length(to) { let room = to[at..] for i in 0..length(text) bound 65536 { room[i] = text[i] } } }"),  // `room` may be shorter than `text`
        ("R011", View, "BODY", "export fn f(v: &[u8]) { if length(v) >= 3 { store(u32, v, 1) } }"),
        ("R011", View, "BODY", "export fn f(p: ptr, n: u64) -> u64 { return length(view_from_pointer([u8], p, n)) }"), ("R011", View, "BODY", "export fn f(p: ptr) -> u64 { return length(view_from_pointer([u32], p, 1073741824)) }"),  // view size limit is 2^32 - 1 bytes
        ("R008", View, "BODY", "export fn f(v: [u32; 1073741824]) -> u64 { return size(v) }"),
        ("R008", View, "BODY", "struct Huge { a: [u32; 1073741824] }\nexport fn f(h: &Huge) -> u64 { return size(h.a) }"),
        ("R008", View, "BODY", "struct Giant { a: [[u8; 65536]; 65536] }\nexport fn f(g: &Giant) -> u64 { return size(g.a) }"),
        ("R012", View, "BODY", "export fn f(v: [u8], a: u64, b: u64) -> u64 { if a <= length(v) and b <= length(v) { return length(v[a..b]) } return 0 }"),
        // Optional values, payload variants and an else branch that fails to leave.
        ("T032", View, "BODY", "fn first(v: [u8]) -> u8? { if length(v) == 0 { return none } return v[0] }\nexport fn f(v: [u8]) -> u8 { let c = first(v = v) return c }"), ("T032", View, "BODY", "fn f(v: [u8]?) -> u64 { return 0 }"), ("T032", View, "BODY", "export fn f(a: fixed64, b: fixed64) -> fixed64 { let d = b - a else { return 0 } return d }"), ("T032", View, "BODY", "fn f(n: u64?) -> u64 { return n }"), ("E014", View, "BODY", "struct Unit { n: u32 }\nfn f(v: &[Unit?; 2]) { if let u = &v[0] { v[1] = none u.n = 1 } }"),
        ("T039", View, "BODY", "enum At { shelf deck(u8) }\nfn f(at: At) -> bool { return at == .deck }"),
        ("A011", View, "BODY", "export fn f(v: [u8], i: u64) -> u8 { let c = v[i] else { let nothing = 0 } return c }"),
        // Invalid loads from bytes and read-only view writes.
        ("T031", View, "BODY", "export fn f(v: [u8]) -> bool { if length(v) == 0 { return false } return load(bool, v) }"), ("T031", View, "BODY", "export fn f(v: [u8]) -> i32 { if length(v) < 8 { return 0 } return round(load(fixed64, v)) }"),
        ("T031", View, "BODY", "export fn f(p: ptr) -> u64 { return length(Box(p).view) }"),
        ("N011", View, "BODY", "export fn f(v: [u8]) { if length(v) > 0 { v[0] = 1 } }"), ("N011", View, "BODY", "export fn f(v: [u8]) { if length(v) > 4 { store(u32, v, 1) } }"),
        ("N011", View, "BODY", "export struct Writer { to: &[u8] }\nexport fn f(all: [Writer]) { if length(all) == 0 { return } let to = all[0].to if length(to) > 0 { to[0] = 1 } }"),
        ("T001", View, "BODY", "fn fill(all: &[[u8]]) { if length(all) > 0 { all[0] = \"constant\" } }\nexport fn f(all: &[&[u8]]) { if length(all) > 0 { fill(all = &all) let line = all[0] if length(line) > 0 { line[0] = 1 } } }"),
        ("N011", View, "BODY", "export fn f(all: [&[u8]]) { if length(all) > 0 { let to = all[0] if length(to) > 0 { to[0] = 1 } } }"),
        ("N011", View, "BODY", "export struct Writer { to: &[u8] }\nexport fn f(all: [Writer]) { if length(all) > 0 { let copy = all[0] let to = copy.to if length(to) > 0 { to[0] = 1 } } }"),
        // Restrictions on where views and references can be stored.
        ("T026", View, "BODY", "struct Eight { to: &[u64; 8] }\nexport fn f() { let box = stack(Eight) }"), ("T026", View, "BODY", "struct All { boxes: &[Box] }\nfn f(all: &All) -> u64 { return length(all.boxes) }"),
        ("T026", View, "BODY", "fn f(r: &Box) -> u64 { var w = &r return length(w.view) }"),
        ("T008", View, "BODY", "state { seen: [u8] = \"\" }\nexport fn f(desk: &State, text: [u8]) { desk.seen = text }"), ("T012", View, "BODY", "foreign puck { fn run(text: [u8]) -> u32 }\nexport fn f(entry: ptr, text: [u8]) -> u32 { return run(at = entry, text = text) }"),
        ("T017", View, "BODY", "export struct Two { a: [u8] b: [u8] }\nexport fn f(v: [u8]) -> Two { return Two(a = v, b = v) }"), ("T020", View, "BODY", "export fn f(n: u32) -> u64 { return length(n[1..3]) }"),
        ("T011", View, "BODY", "fn f() -> [u8; 4]? { return none }"), ("T011", View, "BODY", "struct Arr { a: [u8; 4] }\nfn f() -> Arr? { return none }"),
        ("T029", View, "BODY", "struct Hidden { x: u32 }\nexport fn f(v: [Hidden]) -> u64 { return length(v) }"), ("T029", View, "BODY", "enum Hidden { a }\nexport fn f() -> Hidden? { return none }"),
        // Views referencing stack buffers that must not escape the function.
        ("E011", View, "BODY", "export fn f() -> [u8] { let buffer = stack([u8; 64]) return buffer[0..8] }"), ("E011", View, "BODY", "fn f(box: &Box) { box.view = stack([u8; 64]) }"),
        ("E011", View, "BODY", "export fn f(all: &[[u8]]) { if length(all) > 0 { all[0] = stack([u8; 64]) } }"), ("E011", View, "BODY", "fn put(box: &Box, text: [u8]) { box.view = text }\nfn f(box: &Box) { put(box = &box, text = stack([u8; 64])) }"),
        ("E011", View, "BODY", "fn pick(a: [u8], b: [u8], first: bool) -> [u8] { if first { return a } return b }\nexport fn f(data: [u8]) -> [u8] { return pick(a = data, b = stack([u8; 64]), first = false) }"),
        ("E011", View, "BODY", "export fn f() -> [u8] { let all = stack([[u8]; 2]) all[0] = stack([u8; 64]) return all[0] }"), ("E011", View, "BODY", "export fn f() -> [u8] { let mine = stack(Box) let w = &mine w.view = stack([u8; 64]) return mine.view }"),
        ("E011", View, "BODY", "struct Named { view: [u8] name: [u8; 64] }\nfn keep(box: &Named) { box.view = box.name }\nexport fn f() -> [u8] { let mine = stack(Named) keep(box = &mine) return mine.view }"),
        ("E011", View, "BODY", "struct Named { name: [u8; 64] }\nfn f(box: &Box) { let mine = stack(Named) box.view = mine.name }"),
    ];

    // Try non-overlapping edits including suggestions and placeholders that puckc check --fix skips.
    internal static (string Text, Compiled Last, int Rounds) Fixed(string text) {
        var c = Compile(text);
        var rounds = 0;
        for (; rounds < 12 && c.All.Count > 0; rounds++) {
            var next = Diagnostics.Apply(c.All[0].Source, c.All);
            if (next == text) break;
            text = next;
            c = Compile(text);
        }
        return (text, c, rounds);
    }

    /// <summary>What a pass proves about numbers that it reads twice with <c>latest</c>, and the code that refuses the others.</summary>
    static readonly (string? Code, string Body)[] SnapshotReads = [
        (null, "return u32(latest(span.high) - latest(span.low))"),
        (null, "return u32(latest(spans[i].high) - latest(spans[i].low))"),
        (null, "if let s = latest(some) { return u32(s.high - s.low) } return 0"),
        (null, "return u32(latest(box.to.x) - latest(box.from.x))"),
        (null, "if latest(at) < 8 { return table[latest(at)] } return 0"),
        (null, "if latest(at) < 7 { return table[latest(at) + 1] } return 0"),
        (null, "if latest(span.low) <= latest(spans[i].low) { return u32(latest(spans[i].low) - latest(span.low)) } return 0"),
        ("R001", "return u32(latest(span.low) - latest(span.high))"),
        ("R001", "return u32(latest(spans[0].high) - latest(spans[1].low))"),
        ("R001", "return u32(latest(box.to.x) - latest(box.from.y))"),
        ("R005", "if latest(at) < 9 { return table[latest(at)] } return 0"),
        ("R005", "if latest(at) < 8 { return table[latest(other)] } return 0"),
        ("R005", "if shown(at) < 8 { return table[latest(at)] } return 0"),
        ("R005", "var k = i if latest(row[k]) < 8 { k += 1 return table[latest(row[k])] } return 0"),
        ("R001", "return u32(shown(span.high) - shown_before(span.low))"),
    ];

    public static void Refused() {
        foreach (var (code, body) in SnapshotReads) {
            var snapshotRead = Compile($$"""
                module Shown
                struct Span { low: i32 in 0..=100 = 0 high: i32 in 0..=100 = 9 } where low <= high
                struct Box { from: i32x2 in 0..=9 = (0, 0) to: i32x2 in 0..=9 = (1, 1) } where all(from <= to)
                state { span: Span = Span() spans: [Span; 4] some: Span? = none box: Box = Box() at: u32 = 3 other: u32 = 3 row: [u32; 4] }
                const table: [u32; 8] = [1, 2, 3, 4, 5, 6, 7, 8]
                pass values: compute(2) { kernel(i: element_index) -> u32 { {{body}} } }
                """);
            Assert.Equal(code ?? "", string.Join(' ', snapshotRead.Diagnostics.Select(d => d.Code).Distinct()), body);
        }
        // Comparisons that cannot hold together are told where they stand, each by its place; two that say the same thing twice are fine.
        const string apart = "module M\nfn two(x: i32 in 0..=9, y: i32 in 0..=9) -> i32 where x < y and y < x { return x }\n"
            + "fn three(a: i32 in 0..=9, b: i32 in 0..=9, c: i32 in 0..=9) -> i32 where a < b and b < c and c < a { return a }\n"
            + "fn far(x: i32 in 0..=9, y: i32 in 0..=9) -> i32 where y <= x and x > 20 { return x }\n"
            + "fn same(x: i32 in 0..=9, y: i32 in 0..=9) -> i32 where x <= y and y <= x and x + y <= 18 { return x }\n";
        var never = Compile(apart).All;
        Diagnostic? Of(string name) => never.FirstOrDefault(d => d.Code == "T047" && d.Problem.Contains($"`{name}`"));
        Assert.True(never.Count(d => d.Code == "T047") == 3 && Of("two") is { Message: { Note: { } both, Places.Count: 1 } } && both.Contains("`x < y` and `y < x` cannot both hold")
            && Of("three") is { Message: { Note: { } all, Places.Count: 2 } } && all.Contains("`a < b`, `b < c` and `c < a` cannot all hold")
            && Of("far") is { Message: { Note: { } one, Places.Count: 0 } } && one.StartsWith("`x > 20` cannot hold", StringComparison.Ordinal),
            $"Each comparison that takes part is named.\n{string.Join('\n', never)}");
        Plants.Now = Plants.OppositeUnasked;
        try {
            Assert.True(Compile(apart).All.Where(d => d.Code == "T047").ToList() is [var only] && only.Problem.Contains("`far`"), "opposite unasked: a function whose comparisons contradict each other within the ranges is refused all the same");
        } finally {
            Plants.Now = null;
        }
        const string function = "module M\nfn f(heat: u8, glow: u8, shield: bool) {}\n";
        var omitted = Compile(function + "example { f(heat = 2, shield = true) }");
        Assert.True(omitted.All is [{ Code: "T018", Message.Help: { } add }] && add.Contains("`glow`"), $"Name the missing argument.\n{string.Join('\n', omitted.All)}");
        var unnamed = Compile(function + "example { f(2, 0, true) }");
        Assert.True(unnamed.All is [{ Code: "T033", Trust: Trust.Fix } first] && Compile(Diagnostics.Apply(first.Source, [first], false)).All.Count == 0,
            $"The first edit must name all arguments.\n{string.Join('\n', unnamed.All)}");
        const string table = "module Game\nfn fill() { var a: [[u8; 2]; 2] = stack([[u8; 2]; 2]) a[0][0] = 1 }\n";
        var local = Compile(table);
        Assert.True(local.All is [{ Code: "T011", Trust: Trust.Fix or Trust.Suggestion }], string.Join('\n', local.All));
        var edited = Diagnostics.Apply(local.All[0].Source, local.All);
        Assert.True(edited.Contains("let a = stack([[u8; 2]; 2])") && Compile(edited).All.Count == 0, $"The suggested buffer must check.\n{edited}");
        foreach (var gap in new[] { "", "\t" }) {
            var order = Compile("module Test\nfn f(x: u8) -> u8 { return x }\nworkload" + gap + "(x: u8) { f(x = x) }\nexample { true }\n");
            Assert.True(order.All is [{ Code: "X001", Message.Help: { } move }] && move.Contains("`workload`"), $"A test after `workload` needs a placement error.\n{string.Join('\n', order.All)}");
        }
        // A world whose port reads an export that has an error is not composed.
        var worlds = new Session().Compile([
            new Source("reader.puck", "module Reader\nimport Sender\ninput level: u32?\nworld reader { rate 60 port level from sender.level Reader(level = level) budget { cpu 64 KiB, gpu 1 MiB } }\n"),
            new Source("sender.puck", "module Sender\nstate { level: u32 = 1 }\nworld sender { rate 60 Sender() export level = Sender.level budget { cpu 64 KiB, gpu 1 MiB } }\n"),
        ], true);
        Assert.True(worlds.All.Any(e => e.Code == "N010") && worlds.Worlds.Count == 0, $"A module that does not export its state needs N010, and no world:\n{string.Join('\n', worlds.All)}");
        var kernels = Compile(GpuLaws.Kernels);
        Assert.True(kernels.Succeeded, string.Join('\n', kernels.Diagnostics));
        const string beacons = """
            module Court
            struct Light { ink: u32x3 power: fixed64 }
            state { lights: [Light; 2] }
            fn same(a: T, b: T) -> bool where T in any { return a == b }
            pass ink: compute(2) { kernel(i: element_index) -> u32x3 { shown(lights[i].ink) } }
            pass repeated: compute(2) {
              kernel(i: element_index) -> u32 {
                return if same(a = ink[i], b = ink[0]) and ink[i] == ink[0] then 1 else 0
              }
            }
            pass matches: compute(2) {
              kernel(i: element_index) -> u32 {
                let other = if i == 0 then latest(lights[1]) else latest(lights[0])
                let equal = same(a = latest(lights[i]), b = other)
                return if equal and latest(lights[i]) == other then 1 else 0
              }
            }
            """;
        var same = Compile(beacons);
        Assert.True(same.Succeeded, string.Join('\n', same.Diagnostics));
        var blended = Compile(beacons.Replace("latest", "shown", StringComparison.Ordinal));
        Assert.True(blended.Diagnostics.Any(d => d.Code == "E007"), "An interpolated float cannot stand for a fixed-point member.");
        foreach (var (access, code) in new[] { ("series[777]", "R005"), ("following[i]", "E003") }) {
            var bad = Compile(GpuLaws.Kernels.Replace("series[i]", access, StringComparison.Ordinal));
            Assert.True(bad.Diagnostics.Any(d => d.Code == code), $"{access} should produce {code}: {string.Join('\n', bad.Diagnostics)}");
        }
        // What one block of a call changes, another may not take for what it was, also as the number of an element that an earlier pass made, and in either order.
        const string reads = "read = () { cells[x] }", moves = "move = () { x = 2 }";
        foreach (var (call, last, code) in new[] { ($"after({reads}, {moves})", 2, "R005"), ($"turned({moves}, {reads})", 2, "R005"), ($"after({reads}, {moves})", 1, (string?)null) }) {
            var asked = Compile($$"""
                module Test
                fn after(read: fn() -> i32, move: fn()) -> i32 { move() return read() }
                fn turned(move: fn(), read: fn() -> i32) -> i32 { move() return read() }
                pass cells: compute(2) { kernel(i: element_index) -> i32 { return i } }
                pass seen: compute(2) {
                  kernel(i: element_index) -> i32 {
                    var x: i32 in 0..={{last}} = 0
                    let n = {{call.Replace("x = 2", $"x = {last}", StringComparison.Ordinal)}}
                    return n
                  }
                }
                """);
            Assert.Equal(code ?? "", string.Join(' ', asked.Diagnostics.Where(d => !d.Remark).Select(d => d.Code).Distinct()), $"{call} up to {last}: {string.Join('\n', asked.Diagnostics)}");
        }
        var sampled = Lift.Replace("state {", "struct Dot { pos: fixed64x2 mark: u8 }\nstate { dots: [Dot; 3]", StringComparison.Ordinal)
            .Replace("(corner(i) + (shown(offset), shown(height))", "let mark = shown(dots[i].mark)\n    (corner(i) + shown(dots[i].pos)", StringComparison.Ordinal);
        var read = Compile(sampled);
        Assert.True(read.Succeeded, $"vertex index should be proved in bounds of sampled array:\n{string.Join('\n', read.Diagnostics)}");
        var d = new Diagnostics();
        var tree = Front.Parse(new Source("dots.puck", sampled), d);
        var pass = Checker.Check(tree.Root.All(SyntaxKind.Module).Single(), d, new Dictionary<string, ModuleInterface>()).Passes.Single();
        var mark = pass.Samples.Single(s => s.Stored.Width == 8);
        Assert.Equal((16, 24, Ty.U32), (mark.Offset, mark.Indices.Single().Stride, mark.Type), "sampled byte offset, stride, and type before extraction");
        Assert.True(Compile(sampled.Replace("draw 3", "draw 4", StringComparison.Ordinal)).Diagnostics.Any(d => d.Code == "R005"), "draw 4 must report R005 for reading past sampled array");
        foreach (var program in Cases.Select(c => c.Base).Distinct().Where(p => p != View)) {
            var check = Compile(program);
            Assert.True(check.All.Count == 0, $"base program failed to check:\n{string.Join('\n', check.All)}");
        }
        foreach (var (code, program, from, to) in Cases) {
            var at = program.IndexOf(from, StringComparison.Ordinal);
            Assert.True(at >= 0, $"base program does not contain '{from}'");
            var text = program[..at] + to + program[(at + from.Length)..];
            var c = Compile(text);
            var codes = c.Said.Select(d => d.Code).Distinct();
            Assert.True(program == View ? codes.SequenceEqual([code]) : codes.Contains(code),
                $"{text}\nexpected {code}, got:\n{string.Join('\n', c.All)}");
            Assert.True(c.All.All(d => d.Fix.Count > 0), $"diagnostic missing edit:\n{string.Join('\n', c.All)}");
            Assert.True(c.All.All(d => !d.Problem.Contains('\n') && !d.Problem.EndsWith('.')), "diagnostic problem must be one line without a trailing period");
            if (code == "L003" && program == View) Assert.Equal(1, c.All.Count, "missing quote must produce 1 diagnostic");
            if (code is "T039" or "T041" && to.Contains("'0'")) Assert.True(c.All.Single().Message.Help!.Contains("u8('0')"), "character literal help must suggest explicit conversion `u8('0')`");
            if (code == "L009") Assert.True(c.All.Single() is { Trust: Trust.Placeholder, Message.Help: { } help } && help.Contains("Views.equal"), "byte-comparison help must suggest `Views.equal` without suggesting comparing bytes to text");
            if (code == "L010") Assert.True(c.All.Single().Trust == Trust.Suggestion, "character literal of wrong length must use `Trust.Suggestion`");
            if (code is "S007" or "S010" or "L008" || to == "height + twice(step)") {
                Assert.True(text != Diagnostics.Apply(c.All[0].Source, c.All, false), $"--fix should apply meaning-preserving edit for: {to}");
            }
            if (code is "R001" or "R006" or "R007" or "R009" or "R015" or "R018" or "S005" or "S008" or "T021" or "W001" or "W002" or "W006" || to == "count = height height = clamp") {
                Assert.Equal(text, Diagnostics.Apply(c.All[0].Source, c.All, false), $"--fix must not apply a proposed edit here: {to}");
                if (code == "R015") {
                    var message = c.All.Single().Message;
                    if (to.Contains("-0.1")) Assert.True(message.Problem.Contains("0..=1") && message.Note!.Contains("-0.1..=1.2"), $"R015 diagnostic must show declared and inferred ranges: {message}");
                    var proposed = Diagnostics.Apply(c.All[0].Source, c.All);
                    var checkedOnce = Compile(proposed);
                    Assert.True(proposed.Contains("clamp(") && checkedOnce.Succeeded, $"{proposed}\n{string.Join('\n', checkedOnce.All)}");
                }
                
            }
            var (after, last, rounds) = Fixed(text);
            Assert.True(last.All.Count == 0, $"edits did not yield a valid program after {rounds} rounds:\n{string.Join('\n', last.All)}\n{after}");
        }
        // Expect no diagnostics for the nested u64x4 calls, or R013 for a stack allocation or the inlining limit.
        const string Through = "raw module Four\nfn mixed(v: u64x4) -> u64x4 { WORK return v ^ (v >> 7) }\nfn twice(v: u64x4) -> u64x4 { return mixed(v = mixed(v = v)) }\nexport fn f(p: [u8; 32]) -> u64 { return twice(v = load(u64x4, p)).x }\n";
        foreach (var (work, says) in new[] { ("", null), ("let room = stack(16) store(u64, room, v.x)", "`f` calls `mixed`, which passes or returns `u64x4` and must be inlined. Move `stack(...)`"), (string.Concat(Enumerable.Range(0, 1200).Select(i => $"store(u64, address(far), {i}) ")), "below 2048 operations") }) {
            var late = new Session().Compile([new Source("four.puck", Through.Replace("WORK", work) + "cell far\n")], true).Diagnostics.ToList();
            Assert.True(says is null ? late.Count == 0 : late is [{ Code: "R013" } only] && only.Problem.Contains(says), $"unexpected R013 result for {work.Length}-char body in mixed:\n{string.Join('\n', late)}");
        }
        // Verify code snippets in the `else` overflow help compile when substituted in place.
        // Operands of `|` must fit their type, so `a * b` beside it is refused (unlike in `max(a * b, c)` or as an argument).
        const string Inside = "raw module Inside\nexport fn f(a: i32, b: i32, c: i32) -> i32 { let t: i32 = ((a * b) | 1) + c else { return 0 } return t }\n";
        var before = Compile(Inside);
        Assert.True(before.All is [{ Code: "R001" } refused] && refused.Message.Help!.Contains("else", StringComparison.Ordinal), $"subexpression overflowing its type before `else` must report R001: {string.Join('\n', before.All)}");
        // Extract code snippets containing `(` or `*`, excluding bare keywords such as `else`.
        var offered = System.Text.RegularExpressions.Regex.Matches(before.All[0].Message.Help!, "`([^`]*[(*][^`]*)`").Select(m => m.Groups[1].Value).ToList();
        Assert.True(offered.Count >= 3 && offered.Any(w => w.StartsWith("let ", StringComparison.Ordinal)), $"help must list valid rewrites including a separate `let` binding: {before.All[0].Message.Help}");
        foreach (var way in offered) {
            // Insert a separate `let` with a returning `else` before the statement and substitute its name.
            var after = Compile(way.StartsWith("let ", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.Match(way, @"^let (\w+)") is { Success: true } named
                ? Inside.Replace("{ let t", $"{{ {way.Replace("{ ... }", "{ return 7 }", StringComparison.Ordinal)} let t", StringComparison.Ordinal).Replace("(a * b)", $"({named.Groups[1].Value})", StringComparison.Ordinal)
                : Inside.Replace("(a * b)", $"({way})", StringComparison.Ordinal));
            Assert.True(after.All is [], $"help suggests `{way}`, which fails to compile: {string.Join('\n', after.All)}");
        }
        Console.WriteLine($"front/refused: {Cases.Length} cases");
    }
}
