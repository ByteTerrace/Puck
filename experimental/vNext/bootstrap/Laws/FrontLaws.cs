using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>spec/lang.md: what the front end takes, what it refuses and by which code, and that each fix it offers works.</summary>
public static partial class FrontLaws {
    internal static string Fixture(string name) => File.ReadAllText(Path.Combine(Paths.Root, "bootstrap", "Compiler", "fixtures", name, "slice.puck")).ReplaceLineEndings("\n");
    internal static Compiled Compile(string text, bool compose = false) {
        Source[] sources = [new("slice.puck", text)];
        return compose ? new Session().Compile(sources, true) : new Session().Check(sources);
    }
    static string Told(Compiled c) => string.Join("\n", c.Diagnostics);

    static void Clean(string text, string what) {
        var c = Compile(text);
        Assert.True(c.Succeeded, $"{what} checks:\n{Told(c)}");
    }

    static string FormA(string task) => File.ReadAllText(Path.Combine(Paths.Root, "design", "syntax", "reference", "a", task, "slice.puck"));

    /// <summary>The slice, its edits, the language page's own programs and the syntax test's, all without a diagnostic.</summary>
    [LawSource]
    public static IEnumerable<Law> Accepted() {
        foreach (var name in new[] { "slice", "slice-constant", "slice-color", "slice-spin", "slice-intpos" }) {
            yield return new Law($"front/{name}", () => Clean(Fixture(name), name));
        }
        foreach (var t in Enumerable.Range(1, 6).Select(i => $"T{i}")) {
            yield return new Law($"front/form-a-{t}", () => Clean(FormA(t), $"the form A reference {t}"));
        }
        yield return new Law("front/form-a-trials", () => {
            var files = Directory.GetDirectories(Path.Combine(Paths.Root, "design", "syntax", "trials"), "vnext-syntax-2-a-*").SelectMany(d => Directory.GetFiles(d, "slice.puck", SearchOption.AllDirectories)).ToList();
            Assert.Equal(24, files.Count, "form A's trial snapshots");
            foreach (var f in files) {
                Clean(File.ReadAllText(f), Path.GetRelativePath(Paths.Root, f));
            }
        });
        // The page is the language's definition, so every program on it must pass: §1 whole, §2 as its edit says, §3 in place of the world.
        yield return new Law("front/language-page", () => {
            var blocks = LanguageExamples();
            Clean(blocks[0], "lang.md §1");
            var split = blocks[1].IndexOf("migrate", StringComparison.Ordinal);
            var narrowed = blocks[0].Replace("offset: fixed = 0.1", blocks[1][..split].Trim(), StringComparison.Ordinal).Replace("pass paint", blocks[1][split..] + "pass paint", StringComparison.Ordinal);
            Clean(narrowed, "lang.md §2");
            Clean(blocks[0][..blocks[0].IndexOf("world Hall", StringComparison.Ordinal)] + blocks[2], "lang.md §3");
            foreach (var (b, i) in blocks.Skip(3).Select((b, i) => (b, i))) {
                Clean(b, $"lang.md, program {i + 4}");
            }
        });
    }

    [GeneratedRegex("```puck\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex PuckBlocks();

    internal static List<string> LanguageExamples() =>
        PuckBlocks().Matches(File.ReadAllText(Path.Combine(Paths.Spec, "lang.md")).ReplaceLineEndings("\n")).Select(m => m.Groups[1].Value).ToList();

    // ---- planted errors

    const string Lift = """
        module Lift
        input lever: Stick
        state {
          height: fixed = 0
          offset: fixed = 0.1
          small: fixed32 = 0
          count: i32 = 0
          on: bool = false
          at: vec2 = (0, 0)
        }
        const stride: fixed = 0.01
        const primes: [u32; 3] = (2, 3, 5)
        struct Pair { a: i32 b: i32 }
        fn twice(x: fixed) -> fixed { return x * 2 }
        fn half(x: f32) -> f32 { return x * 0.5 }
        tick {
          let step = lever.y * stride
          height = clamp(height + step, -1, 1)
        }
        pass paint: graphics(screen, clear = (0, 0, 0, 1)) {
          push { at2: f32x2 = (shown(offset), shown(height)),
                 ink: f32x4 = (0, 1, 1, 1) }
          vertex(i: vertex_index) -> position {
            (corner(i) + at2, 0, 1)
          }
          fragment -> color0 { ink }
          draw 3
        }

        world Hall {
          rate 60
          seat pad: Stick
          Lift(lever = pad)
          budget { cpu 64 KiB, gpu 1 MiB }
        }

        """;

    const string Stub = """
        module Main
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
        const table: [u32; 4] = (1, 2, 3, 4)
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
          raise(&desk.seats[min(at, 2)], i64(both.a))
          desk.rounds = 1
          return desk.seats[0].score
        }

        """;

    /// <summary>A module of types and constants, and one that uses them: spec/lang.md §10.</summary>
    const string Kinds = """
        module Main
        import Kinds
        enum Phase: u32 { idle = 0 busy = 1 from working retired gone = 3 }
        struct Row { phase: Phase shape: Kinds.Shape uses: Kinds.Use size2: u64 from width retired old_size }
        state { row: Row = Row(phase = Phase.idle, shape = Kinds.Shape(side = 1), uses = Kinds.Use.read, size2 = 0) count: u32 = 0 }
        export fn run(m: &State, p: &Kinds.Shape) -> u32 {
          p.side = Kinds.most
          m.row.uses = m.row.uses | Kinds.Use.write
          match m.row.phase {
            idle { m.row.phase = Phase.busy }
            busy { m.row.phase = Phase.idle }
            else { return 1 }
          }
          if m.row.phase == Phase.busy { m.count = u32(m.row.uses) & 3 }
          return Kinds.grow(&p) & Kinds.sizes[1]
        }
        module Kinds
        export struct Shape { side: u32 }
        export set Use: u32 { read = 1 write = 2 }
        export enum Place: u8 { left = 0 right = 1 }
        export const most: u32 = 4
        export const sizes: [u32; 2] = (3, 7)
        export fn grow(s: &Shape) -> u32 { return s.side }

        """;

    /// <summary>Each planted error: its code, the base program, what is replaced by what.</summary>
    /// <summary>Every form a view has, in one module (spec/lang.md §11).</summary>
    const string Views = """
        module Views
        export struct Cursor { rest: [u8] }
        struct Pair { key: u32 value: u32 }
        struct Pace { speed: fixed }
        struct Box { view: [u8] }
        const primes: [u8; 5] = (2, 3, 5, 7, 11)

        export fn until(r: &Cursor, stop: u8) -> [u8]? {
          let text = r.rest
          for i in 0..length(text) bound 4294967295 {
            if text[i] == stop {
              r.rest = text[i + 1..]
              return text[0..i]
            }
          }
          return none
        }
        fn first(v: [u8]) -> u32? {
          if length(v) < 4 { return none }
          return load(u32, v)
        }
        fn keep(box: &Box, text: [u8]) { box.view = text }
        export fn sum(data: [u8], last: &[u8; 4], i: u64) -> u32 {
          let count = first(data) else { return 0 }
          let pairs = [Pair; count](data[4..]) else { return 0 }
          var total: u32 = 0
          for i2 in 0..length(pairs) bound 65536 { total = wrap(total + pairs[i2].value) }
          last[0] = u8(total & 255)
          if i < length(data) { total = wrap(total + u32(data[i])) }
          let one = data[i] else { return total }
          let tail = primes[1..3]
          let buffer = stack([u8; 64])
          let box = stack(Box)
          keep(&box, buffer)
          store(u32, &buffer, total)
          let mine = stack(Cursor)
          mine.rest = buffer[0..8]
          let word = until(&mine, 7) else { return 1 }
          let there = claim([Pair], address(data), 0)
          return wrap(total + u32(one) + u32(tail[0]) + u32(length(word) & 7) + u32(size(there) & 1))
        }
        """;

    static readonly (string Code, string Base, string From, string To)[] Planted = [
        ("A011", Views, "let one = data[i] else { return total }", "let one = data[i] else { }"), ("R011", Views, "if i < length(data) {", "if i <= length(data) {"), ("R011", Views, "else { return total }", ""), ("R011", Views, "buffer[0..8]", "buffer[0..80]"),
        ("R011", Views, "if length(v) < 4 {", "if length(v) < 3 {"), ("R012", Views, "primes[1..3]", "primes[i & 7..3]"), ("T031", Views, "[Pair; count](data[4..])", "[Pace; count](data[4..])"), ("T031", Views, "store(u32, &buffer, total)", "let p = Box(address(data))"),
        ("T032", Views, "until(&mine, 7) else { return 1 }", "until(&mine, 7)"), ("T032", Views, "i: u64) -> u32 {", "i: u64?) -> u32 {"), ("E011", Views, "box.view = text }", "box.view = text box.view = stack([u8; 8]) }"),
        ("T026", Views, "struct Box { view: [u8] }", "struct Box { view: [u8; 4] to: &[u8; 4] }"), ("T026", Views, "let box = stack(Box)", "var box = stack(Box)"), ("N011", Views, "last[0] = u8", "data[0] = u8"), ("N011", Views, "store(u32, &buffer, total)", "store(u32, data, total)"),
        ("T020", Views, "primes[1..3]", "total[1..3]"), ("T001", Views, "keep(&box, buffer)", "keep(&box, pairs)"), ("T017", Views, "fn keep(box", "export struct Two { a: [u8] b: [u8] }\nexport fn two(v: [u8]) -> Two { return Two(a = v, b = v) }\nfn keep(box"),
        ("N005", Stub, "foreign win64 {", "foreign puck \"os\" {"),
        ("E008", Stub, "foreign win64 {\n  fn window", "foreign c {\n  fn window"),
        ("T012", Stub, "fn pointer(x: u32)", "} foreign puck { fn pointer(x: u32, ...)"),
        ("L001", Lift, "height + step", "height ! step"), ("L002", Lift, "0.01", "0.01f"), ("L003", Stub, "\"kernel32.dll\"", "\"kernel32.dll"),
        ("S001", Lift, "offset: fixed = 0.1", "offset fixed = 0.1"), ("S002", Lift, "  on: bool", "  ) on: bool"), ("S003", Lift, "const stride", "const if"),
        ("S004", Lift, "state {", "stat {"), ("S004", Lift, "module Lift\n", ""), ("S005", Stub, " bound 8", ""), ("S006", Lift, "x * 2 }", $"{new string('(', 300)}x{new string(')', 300)} }}"),
        ("S007", Lift, "height = clamp", "on = on && true height = clamp"), ("S008", Lift, "height = clamp", "on = 0 < count < 3 height = clamp"),
        ("N001", Lift, "height + step", "hieght + step"), ("N001", Lift, "offset: fixed", "offset: fixd"), ("N001", Lift, "clamp(", "clam("), ("N002", Lift, "offset: fixed", "height: fixed"), ("N002", Lift, "fn twice(x: fixed)", "export fn tick() { }\n        fn twice(x: fixed)"),
        ("N003", Lift, "pass paint", "tick { }\npass paint"), ("N004", Stub, "import Math", "import Mth"), ("N005", Stub, "foreign win64 {", "foreign win32 {"), ("N006", Lift, "= 0.01", "= stride"),
        ("N007", Lift, "height + step", "old.height + step"), ("N008", Lift, "height + step", "height + twice"), ("N009", Lift, "return x * 2", "return height * 2"), ("N010", Lift, "lever.y", "lever.yy"),
        ("N011", Lift, "height = clamp", "step = 0 height = clamp"), ("N011", Lift, "height = clamp", "lever.x = 0 height = clamp"), ("N012", Lift, "  draw 3\n", ""), ("N013", Stub, "module Math\n", "module Math\nimport Main\n"),
        ("T001", Lift, "height = clamp", "count = height height = clamp"), ("T002", Lift, "count: i32 = 0", "count: i32 = 3000000000"), ("T002", Lift, "small: fixed32 = 0", "small: fixed32 = 40000"), ("T003", Lift, "count: i32 = 0", "count: i32 = 1.5"),
        ("T004", Lift, "at: vec2 = (0, 0)", "at: vec2 = (0, 0, 0)"), ("T005", Lift, "height = clamp", "small = small + step height = clamp"), ("T006", Lift, "height + step", "height + on"), ("T007", Lift, "height = clamp", "on = at == at height = clamp"),
        ("T008", Lift, "count: i32 = 0", "count: ptr = 0"), ("T009", Lift, "input lever: Stick", "input lever: fixed"), ("T009", Lift, "seat pad: Stick", "seat pad: Wheel"), ("T010", Lift, "{ a: i32 b: i32 }", "{ }"),
        ("T001", Stub, "return sum & 255", "return u32(mul_wide(sum, 2) & 255)"), ("T001", Stub, "return sum & 255", "return u32(add_carry(1, 2, 1).sum & 255)"),
        ("T011", Lift, "height = clamp", "count = primes height = clamp"), ("T012", Stub, "message: u32", "message: vec2"), ("T013", Lift, "at: vec2 =", "at: vec2<ptr> ="), ("T014", Lift, "count: i32 = 0", "count: pool = 0"),
        ("T015", Lift, "const stride: fixed = 0.01", "const stride: Pair = 0.01"), ("T016", Lift, "(2, 3, 5)", "(2, 3)"), ("T017", Stub, "fn add(a: u32,", "fn add(v: vec2, a: u32,"), ("T018", Lift, ", -1, 1)\n", ", -1)\n"),
        ("T019", Lift, "height + step", "wide(height) + step"), ("T020", Lift, "height + step", "height[0] + step"), ("T021", Lift, "height = clamp", "let p = Pair(a = 1) height = clamp"), ("T022", Lift, "height = clamp", "height height = clamp"), ("T022", Lift, "{ return x * 2 }", "{ x * 2 }"), ("T022", Stub, "sum = wrap(sum + table[i]) }", "sum = wrap(sum + table[i]) sum }"),
        ("T023", Lift, "ink: f32x4 =", "a1: f32x4 = (0, 0, 0, 0), a2: f32x4 = (0, 0, 0, 0), a3: f32x4 = (0, 0, 0, 0), a4: f32x4 = (0, 0, 0, 0), a5: f32x4 = (0, 0, 0, 0), a6: f32x4 = (0, 0, 0, 0), a7: f32x4 = (0, 0, 0, 0), ink: f32x4 ="),
        ("T024", Stub, "store(u32, buffer, 7)", "store(u32, buffer, 7) exchange(i32, buffer, 7)"), ("T018", Stub, "store(u32, buffer, 7)", "store(u32, buffer, 7) swap_if(u32, buffer, 7)"),
        ("T027", Kinds, "enum Phase: u32", "enum Phase: fixed"), ("T027", Kinds, "set Use: u32", "set Use: u128"), ("T028", Kinds, "busy = 1", "busy = 0"), ("T028", Kinds, "write = 2", "write = 1"), ("A003", Kinds, "busy = 1", "busy"), ("T010", Kinds, "{ left = 0 right = 1 }", "{ }"),
        ("T002", Kinds, "right = 1", "right = 256"), ("A004", Kinds, "right = 1", "right = if most > 1 then 1 else 2"), ("N002", Kinds, "right = 1", "left = 1"), ("F001", Kinds, "from working", "from idle"), ("F002", Kinds, "retired gone = 3", "retired idle = 3"), ("T028", Kinds, "retired gone = 3", "retired gone = 1"),
        ("F001", Kinds, "from width", "from phase"), ("F002", Kinds, "retired old_size", "retired shape"), ("N006", Kinds, "size2: u64 from", "again: Row size2: u64 from"), ("N006", Kinds, "right = 1", "right = u8(Place.left) + 1"),
        ("T029", Kinds, "export struct Shape", "struct Inner { x: u32 }\nexport struct Wrap { inner: [Inner; 2] }\nexport struct Shape"), ("T029", Kinds, "export fn grow(s: &Shape) -> u32", "enum Tone: u32 { low = 0 }\nexport fn tone() -> Tone { return Tone.low }\nexport fn grow(s: &Shape) -> u32"),
        ("T029", Kinds, "export const most", "enum Tone: u32 { low = 0 }\nexport const tone: Tone = Tone.low\nexport const most"),
        ("T030", Kinds, "match m.row.phase {", "match m.count { idle { } }\n  match m.row.phase {"), ("T030", Kinds, "match m.row.phase {", "match m.row.uses { read { } }\n  match m.row.phase {"), ("A010", Kinds, "    busy { m.row.phase = Phase.idle }\n", ""), ("N010", Kinds, "    busy {", "    bussy {"), ("N002", Kinds, "    busy {", "    idle { } busy {"), ("N003", Kinds, "    else {", "    else { } else {"),
        ("N001", Kinds, "import Kinds\n", ""), ("N010", Kinds, "&Kinds.Shape)", "&Kinds.Shpe)"), ("N010", Kinds, "Kinds.most", "Kinds.mots"), ("N010", Kinds, "Phase.busy }", "Phase.bsy }"), ("N008", Kinds, "Kinds.most", "Kinds.Shape"), ("N008", Kinds, "Kinds.most", "Kinds.grow"), ("N008", Kinds, "Kinds.most", "Kinds.most()"), ("T011", Kinds, "Kinds.most", "Kinds.sizes"), ("R005", Kinds, "sizes[1]", "sizes[2]"),
        ("N001", Kinds, "&Kinds.Shape)", "&Kind.Shape)"), ("T001", Kinds, "Kinds.grow(&p)", "Kinds.grow(&m.row)"), ("T001", Kinds, "Kinds.grow(&p)", "Kinds.grow(address(p.side))"), ("T001", Kinds, "Kinds.Use.write", "2"), ("T001", Kinds, "== Phase.busy", "== 1"), ("T001", Kinds, "== Phase.busy", "== Kinds.Place.left"), ("T007", Kinds, "== Phase.busy", "> Phase.idle"), ("T006", Kinds, "= Phase.busy }", "= Phase.busy + 1 }"),
        ("N008", Kinds, "p.side = Kinds.most", "store(Kinds.Shape, address(p), 1) p.side = Kinds.most"), ("T024", Kinds, "p.side = Kinds.most", "add(Phase, address(p), Phase.busy) p.side = Kinds.most"), ("S001", Kinds, "match m.row.phase {", "match m.row.phase"), ("S003", Kinds, "const most", "const match"), ("S002", Kinds, "read = 1 write", "read = 1, write"),
        ("W001", NodePlanLaws.Fixture, "  rate 60\n", ""), ("W002", NodePlanLaws.Fixture, "rate 60", "rate 11"), ("N002", NodePlanLaws.Fixture, "node Linux", "node Windows"), ("N003", NodePlanLaws.Fixture, "  rate 60\n", "  rate 60\n  rate 30\n"), ("N004", NodePlanLaws.Fixture, "entry sched()", "entry shced()"),
        ("W009", NodePlanLaws.Fixture, "  os windows\n", ""), ("W009", NodePlanLaws.Fixture, "os windows", "os window"), ("W010", NodePlanLaws.Fixture, "  entry sched()\n", ""), ("W010", NodePlanLaws.Fixture, "entry sched()", "entry os()"),
        ("W010", NodePlanLaws.Fixture, "boot: ptr) -> u32 {", "boot: ptr, more: u32) -> u32 {"), ("W010", NodePlanLaws.Fixture, "  entry sched()\n", "  entry sched()\n  watch()\n}\nmodule watch tick { }\nnode Third {\n  os linux\n  rate 60\n  worlds 1\n  retiring 1\n  entry sched()\n"),
        ("W011", NodePlanLaws.Fixture, "  worlds 16\n", ""), ("W011", NodePlanLaws.Fixture, "  retiring 2\n", "  retiring 0\n"), ("W006", NodePlanLaws.Fixture, "scratch 4 MiB, ", ""), ("W006", NodePlanLaws.Fixture, "  budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }\n", ""),
        ("W007", NodePlanLaws.Fixture, "staging 32 MiB", "stagnig 32 MiB"), ("W007", NodePlanLaws.Fixture, "code 16 MiB", "code 16 us @ deck"), ("S004", NodePlanLaws.Fixture, "retiring 2", "retirng 2"), ("S004", NodePlanLaws.Fixture, "node Windows", "nod Windows"),
        ("R005", Desk, "min(at, 2)", "at"), ("T011", Desk, "let both = desk.pair", "let both = desk.pair let seat = desk.seats[0]"), ("T011", Desk, "let both = desk.pair", "let both = desk.pair let all = desk.seats"),
        ("T011", Desk, "seat: &Seat", "other: Seat, seat: &Seat"), ("T014", Desk, "export fn run", "tick { }\nexport fn run"), ("A003", Desk, "seats: [Seat; 3] = 0", "seats: [Seat; 3]"), ("A004", Desk, "seats: [Seat; 3] = 0", "seats: [Seat; 3] = 1"),
        ("T026", Desk, "raise(&desk.seats[min(at, 2)]", "raise(&both"), ("T026", Desk, "let both = desk.pair", "let both: &Pair = desk.pair"), ("T026", Desk, "rounds: u32 = 0", "rounds: u32 = 0 one: &Pair = 0"), ("T026", Desk, "&desk.seats[min(at, 2)]", "&desk.rounds"),
        ("T001", Desk, "raise(&desk.seats[min(at, 2)]", "raise(desk.seats[min(at, 2)]"), ("T008", Desk, "name: [u8; 4]", "name: [ptr; 4]"), ("N011", Desk, "desk.rounds = 1", "desk = 1"), ("N001", Desk, "&State", "&Stat"),
        ("E001", Lift, "offset: fixed", "offset: f32"), ("E001", Lift, "let step =", "let step: f32 ="), ("E001", Lift, "height + step", "shown(height) + step"), ("E001", Lift, "height = clamp", "half(0.5) height = clamp"),
        ("E002", Lift, "height = clamp", "let b = stack(16) height = clamp"), ("E002", Lift, "height = clamp", "add(u32, null, 1) height = clamp"), ("E003", Lift, "(corner(i) + at2, 0, 1)", "let t = twice(1)\n    (corner(i) + at2, 0, 1)"), ("E004", Lift, "return x * 2", "return twice(x)"),
        ("E005", Lift, "(corner(i) + at2, 0, 1)", "(corner(i) * height + at2, 0, 1)"), ("E006", Lift, "height = clamp", "let c = corner(0) height = clamp"), ("E007", Lift, "shown(height)", "shown(height) * 2"),
        ("R001", Lift, "height = clamp", "count = count + 1 height = clamp"), ("R002", Lift, "height + step", "height / offset"), ("R003", Lift, "height = clamp", "count = count / (if count == 0 then 1 else count) height = clamp"),
        ("R004", Lift, "height = clamp", "count = count >> count height = clamp"), ("R005", Stub, "table[i & 3]", "table[i]"), ("R006", Lift, "step, -1, 1)", "step, 1, -1)"), ("R007", Lift, "height = clamp", "count = round(offset) height = clamp"),
        ("R008", Lift, "draw 3", "draw 0"), ("R009", Stub, "for i in 0..4 { sum = wrap(sum + table[i]) }", "for i in 0..load(u32, buffer) { sum = wrap(sum + i) }"),
        ("A001", Lift, "let step = lever.y * stride", "var step: fixed"), ("A002", Lift, "pass paint", "migrate { height = old.height }\npass paint"), ("A003", Lift, "count: i32 = 0", "count: i32"), ("A004", Lift, "= 0.01", "= twice(2)"),
        ("A005", Lift, "height = clamp", "break height = clamp"), ("A006", Lift, "return x * 2", "return x * 2 return x"), ("A007", Lift, "{ return x * 2 }", "{ if x > 0 { return x } }"), ("A008", Lift, "let step = lever.y * stride", "var step"),
        ("F001", Lift, "offset: fixed = 0.1", "offset: fixed = 0.1 from height"), ("F002", Lift, "offset: fixed = 0.1", "offset: fixed = 0.1 retired height"), ("F003", Lift, "on: bool", $"{new string('a', 70)}: bool"),
        ("W001", Lift, "  rate 60\n", ""), ("W002", Lift, "rate 60", "rate 11"), ("W003", Lift, "lever = pad", "lever = pda"), ("W004", Lift, "lever = pad", "levre = pad"), ("W005", Lift, "lever = pad", ""),
        ("W006", Lift, "  budget { cpu 64 KiB, gpu 1 MiB }\n", ""), ("W007", Lift, "64 KiB", "64 kilobytes"),
    ];

    /// <summary>Applies fixes until nothing is refused: what <c>puckc check --fix</c> does.</summary>
    static (string Text, Compiled Last, int Rounds) Fixed(string text) {
        var c = Compile(text);
        var rounds = 0;
        for (; rounds < 12 && !c.Succeeded; rounds++) {
            var next = Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics);
            if (next == text) {
                break;
            }
            text = next;
            c = Compile(text);
        }
        return (text, c, rounds);
    }

    [LawSource]
    public static IEnumerable<Law> PlantedErrors() {
        var seen = new Dictionary<string, int>();
        foreach (var (code, program, from, to) in Planted) {
            var nth = seen[code] = seen.GetValueOrDefault(code) + 1;
            yield return new Law($"front/planted-{code}{(nth == 1 ? "" : $"-{nth}")}", () => {
                Clean(program, "the base program");
                Assert.True(program.Contains(from, StringComparison.Ordinal), $"the base program holds '{from}'");
                var at = program.IndexOf(from, StringComparison.Ordinal);
                var text = program[..at] + to + program[(at + from.Length)..];
                var c = Compile(text);
                var first = c.Diagnostics.FirstOrDefault(d => d.Code == code);
                Assert.True(first is not null, $"'{from}' → '{to}' is refused with {code}, not:\n{Told(c)}");
                Assert.True(c.Diagnostics.All(d => d.Fix.Count > 0), $"every diagnostic carries a fix:\n{Told(c)}");
                Assert.True(c.Diagnostics.All(d => !d.Problem.Contains('\n') && !d.Problem.EndsWith('.')), "each problem is one sentence");
                var (after, last, rounds) = Fixed(text);
                Assert.True(last.Succeeded, $"the fixes lead to a program that checks; after {rounds} rounds:\n{Told(last)}\n{after}");
            });
        }
    }

    /// <summary>
    /// What <c>--fix</c> does by itself never loses code: a slip of two letters is put right, an unknown name with nothing near
    /// it stays for its author, marked as a stand-in.
    /// </summary>
    [Law("front/fix-keeps-code")]
    public static void FixKeepsCode() {
        var text = Fixture("slice").Replace("vel * drag", "vle * drag + thrust", StringComparison.Ordinal).Replace("rate 60", "rate 61", StringComparison.Ordinal);
        var c = Compile(text);
        Assert.Equal("N001 False, N001 True, W002 False", string.Join(", ", c.Diagnostics.Select(d => $"{d.Code} {d.StandIn}")), Told(c));
        Assert.Equal(Fixture("slice").Replace("vel * drag", "vel * drag + thrust", StringComparison.Ordinal), Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics, false), "the slips are mended and 'thrust' is left");
    }

    [GeneratedRegex("\"([LSNTERAFW][0-9]{3})\"")]
    private static partial Regex DiagnosticCode();

    /// <summary>Every code the compiler's source can give is planted above, or named here with the law that shows it; and the language page lists each.</summary>
    [Law("front/every-code")]
    public static void EveryCode() {
        var compiler = Path.Combine(Paths.Root, "bootstrap", "Compiler");
        var given = new[] { "Front", "Products" }.SelectMany(d => Directory.GetFiles(Path.Combine(compiler, d), "*.cs")).SelectMany(f => DiagnosticCode().Matches(File.ReadAllText(f))).Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal).ToList();
        var shown = Planted.Select(p => p.Code).Concat(["F004", "F005", "S009", "W008", "A009", "E009", "E010", "N014", "N015", "R010", "T025", "W012"]).ToHashSet();  // products/migrate-unused, products/migrate-two-layouts, front/bounds, products/native-module; interfaces/refuse-* and interfaces/os-only-*
        var page = File.ReadAllText(Path.Combine(Paths.Spec, "lang.md"));
        Assert.Equal("", string.Join(' ', given.Where(c => !shown.Contains(c))), "codes without a planted error");
        Assert.Equal("", string.Join(' ', shown.Where(c => !given.Contains(c)).Order(StringComparer.Ordinal)), "planted codes nothing gives");
        Assert.Equal("", string.Join(' ', given.Where(c => !page.Contains($"`{c}`", StringComparison.Ordinal))), "codes spec/lang.md does not list");
    }

    /// <summary>
    /// What a compile holds is bounded by its sources (driver 9): a file past a mebibyte is refused before it is read into
    /// anything, the largest one compiles inside the stated memory, and a session that meets hundreds of versions keeps few.
    /// </summary>
    [Law("front/bounds", Most = 112)]  // the largest source the compiler takes, as the memory it may take
    public static void Bounds() {
        Assert.Refuses("S009", () => _ = new Source("big.puck", new string(' ', Source.MostCharacters + 1)), "a source past the bound");
        var one = "fn f0(x: i32) -> i32 { return clamp(x, 0, 9) * 2 + missing }\n";
        var sb = new System.Text.StringBuilder("module Big\n");
        for (var i = 0; sb.Length + one.Length + 8 < Source.MostCharacters; i++) {
            sb.Append(one.Replace("f0", $"f{i}", StringComparison.Ordinal));
        }
        var big = Compile(sb.ToString());
        Assert.Equal(Diagnostics.Most, big.Diagnostics.Count, "a file of errors reports its first ones");
        var session = new Session();
        var text = Fixture("slice");
        for (var i = 1; i <= 300; i++) {
            Assert.True(session.Compile([new Source("slice.puck", text.Replace("0.004", $"0.{i:0000}", StringComparison.Ordinal))], true).Succeeded, "an edit composes");
        }
        Assert.True(session.Held <= Session.MostBuilt, $"300 edits leave {session.Held} modules' products held");
    }

    [Law("front/diagnostic-bound")]
    public static void DiagnosticBound() {
        var text = string.Join('\n', Enumerable.Range(0, Diagnostics.Most + 4).Select(i => $"module M{i} tick {{ unknown = 0 }}"));
        Assert.Equal(Diagnostics.Most, Compile(text).Diagnostics.Count, "the bound covers the entire compilation");
    }

    [Law("front/fix-stick-direction")]
    public static void StickDirection() {
        var clean = Fixture("slice");
        var typo = Compile(clean.Replace("steer.dir", "steer.dri", StringComparison.Ordinal));
        Assert.Equal("N010", typo.Diagnostics.Single().Code, Told(typo));
        Assert.Equal(clean, Diagnostics.Apply(typo.Diagnostics[0].Source, typo.Diagnostics, false), "both stick axes survive a transposition");
    }

    [Law("front/fix-vector-divisor")]
    public static void VectorDivisor() {
        var source = Fixture("slice").Replace("drag + steer.dir", "drag / steer.dir", StringComparison.Ordinal);
        var c = Compile(source);
        var error = c.Diagnostics.Single();
        Assert.Equal("R002", error.Code, Told(c));
        Assert.Equal(source, Diagnostics.Apply(error.Source, c.Diagnostics, false), "automatic repair must not discard the divisor");
        Clean(Diagnostics.Apply(error.Source, c.Diagnostics), "the stand-in for the divisor");
    }

    [Law("front/saturation-can-make-zero")]
    public static void SaturationCanMakeZero() {
        const string source = """
            module Steps
            export fn scale(x: i32) -> u8 {
              if x == 0 { return 0 }
              let step = sat(u8(x))
              return 255 / step
            }
            """;
        var c = Compile(source);
        Assert.Equal("R002", string.Join(' ', c.Diagnostics.Select(d => d.Code)), "a negative x saturates to zero");
        Clean(Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics, false), "guard the divisor after saturation");
        Clean(source.Replace("x == 0", "x <= 0", StringComparison.Ordinal), "a positive x stays positive");
        Clean("""
            module Magnitude
            export fn f(x: i32) -> u8 {
              if x == 0 or x == -2147483648 { return 0 }
              let step = sat(u8(abs(x)))
              return 255 / step
            }
            """, "a nonzero magnitude cannot saturate down to zero");
        Clean(source.Replace("u8", "i8", StringComparison.Ordinal).Replace("255", "127", StringComparison.Ordinal),
            "signed saturation preserves a nonzero value of either sign");
    }

    [Law("front/missing-name-after-main")]
    public static void MissingModuleName() {
        var text = "module Main\nmodule\n";
        var c = Compile(text);
        Assert.True(c.Diagnostics.Any(d => d.Code == "S001"), Told(c));
        Assert.True(Fixed(text).Last.Succeeded, "a missing name next to the suggested one can be repaired");
    }

    /// <summary>A module that did not check is still there: what imports it is told nothing about it, and its own errors still are.</summary>
    [Law("front/broken-import")]
    public static void BrokenImport() {
        Source[] Files(string words) => [new("main.puck", "module Main\nimport Words\nfn twice(x: u32) -> u32 { return wrap(Words.output(x) + 1) + missing }\n"), new("words.puck", words)];
        foreach (var (words, codes) in new[] {
            ("module Words\nexport fn output(x: u32 -> u32 { return x }\n", "N001"), ("module Words\nexport fn output(x: u32) -> u32 { return y }\n", "N001"), ("module Others\n", "N001 N004 N008"),
        }) {
            var c = new Session().Check(Files(words));
            Assert.Equal(codes, string.Join(' ', c.Diagnostics.Where(d => d.Source.Path == "main.puck").Select(d => d.Code).Order(StringComparer.Ordinal)), $"main.puck beside {words}{Told(c)}");
            Assert.True(words.Contains("Others", StringComparison.Ordinal) || c.Diagnostics.Any(d => d.Source.Path == "words.puck"), "and the broken module says what is wrong with it");
        }
    }

    [Law("front/read-bound")]
    public static void ReadBound() {
        var file = Path.GetTempFileName();
        try {
            using (var stream = File.OpenWrite(file)) {
                stream.SetLength(16 * Source.MostCharacters);
            }
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Refuses("S009", () => Files.Read(Path.GetDirectoryName(file)!, file), "a file past the bound");
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(bytes < 8 * Source.MostCharacters, $"reading an oversized source allocated {bytes} bytes");
        } finally {
            File.Delete(file);
        }
    }

    [Law("front/fix-json")]
    public static void FixJson() {
        var file = Path.GetTempFileName();
        var stdout = Console.Out;
        using var log = new StringWriter();
        try {
            File.WriteAllText(file, "module M state { height: fixed = 0 } tick { height = hieght + strength }");
            Console.SetOut(log);
            Assert.Equal(1, Compiler.Program.Main(["check", file, "--json", "--fix"]), "a stand-in remains");
            using var json = System.Text.Json.JsonDocument.Parse(log.ToString());
            var error = json.RootElement;
            Assert.Equal("N001", error.GetProperty("code").GetString(), "unknown name");
            Assert.True(error.GetProperty("standIn").GetBoolean(), "replacement loses code");
            var edited = File.ReadAllText(file);
            var fix = error.GetProperty("fix")[0];
            var (start, end) = (fix.GetProperty("start").GetInt32(), fix.GetProperty("end").GetInt32());
            Assert.Equal("strength", edited[start..end], "offsets refer to the file after --fix");
            Clean(edited[..start] + fix.GetProperty("text").GetString() + edited[end..], "applying the JSON edit");
        } finally {
            Console.SetOut(stdout);
            File.Delete(file);
        }
    }

    // ---- recovery

    /// <summary>
    /// Damaged programs: the tree still gives the file back, nothing throws, every span lies in the file, and a program
    /// that does not parse says so with a fix.
    /// </summary>
    [Law("front/damaged")]
    public static void Damaged() {
        var rng = new Random(4);
        string[] words = ["node", "&", "{", "}", "(", ")", ",", "=", ":", "if", "let", "for", "module", "world", "tick", "state", "0.5", "x", "\"", "->", "..", "@", "*", "-", "//", "enum", "set", "match", "export", "else", "retired", "from", "\n", "é", "foreign", "migrate", "[", "]", "<", ">"];
        foreach (var program in new[] { Lift, Stub, Desk, Kinds, NodePlanLaws.Fixture, Fixture("slice"), FormA("T4"), FormA("T6") }) {
            for (var i = 0; i < 400; i++) {
                var text = program.ReplaceLineEndings("\n");
                for (var k = rng.Next(1, 5); k > 0; k--) {
                    var at = rng.Next(text.Length);
                    var cut = rng.Next(3) == 0 ? 0 : Math.Min(rng.Next(1, 30), text.Length - at);
                    text = text[..at] + (rng.Next(2) == 0 ? words[rng.Next(words.Length)] : "") + text[(at + cut)..];
                    if (text.Length == 0) {
                        break;
                    }
                }
                var d = new Diagnostics();
                var source = new Source("slice.puck", text);
                Assert.Equal(text, Parser.Parse(source, d).ToText(), "the tree gives the damaged file back");
                Compiled c;
                try {
                    c = Compile(text, true);
                } catch (Exception e) {
                    throw new LawFailure($"{e.GetType().Name}: {e.Message}\n{e.StackTrace}\non:\n{text}");
                }
                foreach (var x in c.Diagnostics) {
                    Assert.True(x.Span.Start >= 0 && x.Span.End <= text.Length && x.Span.Start <= x.Span.End && x.Fix.All(e => e.Span.Start >= 0 && e.Span.End <= text.Length), $"{x} lies in the file");
                    Assert.True(x.Fix.Count > 0, $"{x} carries a fix, on:\n{text}");
                }
                Assert.True(!d.Any || !c.Succeeded, "a syntax error refuses the program");
            }
        }
    }
}
