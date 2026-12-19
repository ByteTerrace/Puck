using System.Buffers.Binary;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Enums and sets of bits (spec/lang.md §10): named numbers that are a type of their own, what a number without a name
/// does, a match that says something for every name, and how a running world's numbers keep their names across an edit.
/// </summary>
public static unsafe class EnumLaws {
    static Compiled Good(string text, Session? session = null, bool compose = false) {
        var c = (session ?? new Session()).Compile([new Source("e.puck", text)], compose);
        Assert.True(c.Succeeded, $"it compiles:\n{string.Join("\n", c.Diagnostics)}\n{text}");
        return c;
    }

    const string Desk = """
        module Desk
        enum Phase: u32 { idle = 0 busy = 1 gone = 4000000000 }
        enum Error: i32 { none = 0 lost = -4 out = -1000001004 }
        enum Small: u8 { a = 1 b = 200 }
        struct Seat { phase: Phase error: Error small: Small many: [Phase; 2] }
        state { seat: Seat = 0 phase: Phase = Phase.busy codes: [u32; 2] = 0 }
        const first: Phase = Phase.idle
        const order: [Phase; 3] = (Phase.gone, Phase.idle, Phase.busy)
        fn next(p: Phase) -> Phase { return if p == Phase.idle then Phase.busy else Phase.gone }
        fn says(p: Phase) -> u32 {
          match p {
            idle { return 10 }
            busy, gone { return 11 }
            else { return 12 }
          }
        }
        export fn run(desk: &State, p: ptr, i: u32) -> u64 {
          desk.seat.phase = next(desk.phase)
          desk.seat.many[1] = order[min(i, 2)]
          desk.seat.error = Error.lost
          desk.seat.small = Small(u8(i & 255))
          desk.phase = first
          let read = load(Phase, p)
          store(Phase, p, next(read))
          if desk.seat.small != Small.b and Small.b != desk.seat.small { desk.codes[0] = 1 }
          desk.codes[1] = says(read)
          return u64(desk.seat.phase) + u64(u32(Phase.busy)) * 4294967296
        }
        """;

    /// <summary>Kept in state, in structs and tables, passed, returned, compared, and read through an address; a number all the while.</summary>
    [Law("enums/values")]
    public static void Values() {
        var m = Good(Desk).Modules["Desk"];
        var layout = LayoutDescriptor.Decode(m.Bytes[m.State.Hash]);
        Assert.Equal((32, 20, 4, 1u), (layout.Size, layout.Locate("phase").Offset, layout.Locate("seat/error").Offset, BinaryPrimitives.ReadUInt32LittleEndian(layout.Defaults.AsSpan(20))),
            "the block's size, where the phase and the seat's error lie, and the phase's default");
        using var native = Native.Load(m.Pir!, ["run"]);
        using var block = new Room(layout.Defaults);
        using var word = new Room(new byte[8]);
        uint Word(int at) => BinaryPrimitives.ReadUInt32LittleEndian(block.Span[at..]);
        Assert.Equal(4000000000UL + (1UL << 32), (ulong)native.Call("run", (long)block, (long)word, 0), "busy becomes gone, and busy is 1");
        Assert.Equal((4000000000U, 0xFFFFFFFCU, 0u, 4000000000U), (Word(0), Word(4), (uint)block.Span[8], Word(16)), "the seat's phase, error, small and second of many");
        Assert.Equal((0u, 1u, 10u), (Word(20), Word(24), Word(28)), "the phase, whether small is b, and what idle says");
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(word.Span), "idle in memory becomes busy");
        // Seven has no name: it is none of them, so next gives what it gives everything else and the match its else.
        BinaryPrimitives.WriteUInt32LittleEndian(word.Span, 7);
        native.Call("run", (long)block, (long)word, 200);
        Assert.Equal((4000000000U, 200u, 12u), (BinaryPrimitives.ReadUInt32LittleEndian(word.Span), (uint)block.Span[8], Word(28)), "a number without a name");
    }

    /// <summary>
    /// A number without a name, read through an address or come from foreign code: the compiler proves nothing from the names,
    /// so it equals none of them, indexes nothing and passes on as it is, and a match without an else does nothing for it.
    /// </summary>
    [Law("enums/unnamed")]
    public static void Unnamed() {
        var c = Good("""
            module Codes
            enum Result: i32 { success = 0 not_ready = 1 lost = -4 }
            foreign c { fn ask(x: i32) -> Result }
            const words: [u32; 3] = (5, 6, 7)
            export fn kind(p: ptr) -> u32 {
              var n: u32 = 0
              match load(Result, p) {
                success { n = 1 }
                not_ready { n = 2 }
                lost { n = 3 }
              }
              return n
            }
            export fn back(p: ptr) -> i32 { return i32(load(Result, p)) }
            export fn asked(f: ptr, x: i32) -> i32 {
              let result = ask(f, x)
              match result {
                success, not_ready, lost { return 3 }
                else { return i32(result) }
              }
            }
            """);
        using var native = Native.Load(c.Modules["Codes"].Pir!, ["kind", "back", "asked"]);
        using var word = new Room(new byte[8]);
        foreach (var (n, want) in new[] { (0, 1L), (1, 2L), (-4, 3L), (2, 0L), (-1000257000, 0L), (int.MinValue, 0L) }) {
            BinaryPrimitives.WriteInt32LittleEndian(word.Span, n);
            Assert.Equal(want, native.Call("kind", (long)word), $"the arm {n} takes");
            Assert.Equal(n, (int)native.Call("back", (long)word), "the number comes back out as it was");
            Assert.Equal(want == 0 ? n : 3, (int)native.Call("asked", (nint)(delegate* unmanaged<int, int>)&Answer, n), $"foreign result {n}");
        }
        foreach (var (text, code) in new[] {
            ("module M\nenum E: u32 { a = 0 b = 1 }\nconst t: [u32; 2] = (5, 6)\nexport fn f(p: ptr) -> u32 { return t[u32(load(E, p))] }\n", "R005"),
            ("module M\nenum E: u32 { a = 0 b = 1 }\nexport fn f(p: ptr) -> u32 {\n  match load(E, p) { a { return 1 } b { return 2 } }\n}\n", "A007"),
        }) {
            Assert.Equal(code, string.Join(' ', FrontLaws.Compile(text).Diagnostics.Select(d => d.Code)), $"the names prove nothing of what memory holds: {text}");
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    static int Answer(int result) => result;

    /// <summary>The words that begin an item or a lineage are names like any other where a name stands.</summary>
    [Law("enums/words-as-names")]
    public static void WordsAsNames() {
        var c = Good("""
            module B
            export struct Y { state: u32 from: u32 set: u32 retired: u32 enum: u32 }
            export enum Words: u32 { state = 0 tick = 1 set = 2 from = 3 retired = 4 enum = 5 last = 6 from first }
            export fn two(w: Words, y: &Y) -> u32 {
              match w {
                state { return y.state }
                tick, set { return 2 }
                from, last { return y.from }
                retired, enum { return 4 }
              }
              return y.set
            }
            """);
        var words = (Ty.Enum)c.Modules["B"].Interface.Type("Words")!;
        Assert.Equal("state tick set from retired enum last", string.Join(' ', words.Values.Select(v => v.Name)), "the names");
        Assert.Equal("first", string.Join(' ', words.Values.SelectMany(v => v.Was)), "and the one lineage");
    }

    /// <summary>The subject of a match is read once: another thread may change the word between two arms.</summary>
    [Law("enums/match-reads-once")]
    public static void ReadsOnce() {
        var pir = Printer.Print(Good("module M\nenum E: u32 { a = 0 b = 1 c = 2 }\nexport fn f(p: ptr) -> u32 {\n  match load(E, p) { a { return 1 } b { return 2 } c { return 3 } else { return 4 } }\n}\n").Modules["M"].Pir!);
        Assert.Equal(1, pir.Split("load u32").Length - 1, $"one load:\n{pir}");
    }

    /// <summary>A match with an arm for each of many names finds one by halving, so its depth, which the compiler's stack follows, stays small.</summary>
    [Law("enums/many-names", Most = 96)]  // a match with the most arms, compiled
    public static void Many() {
        const int most = 1000;
        var names = Enumerable.Range(0, most).ToList();
        var c = Good($"module M\nenum E: u32 {{ {string.Join(' ', names.Select(i => $"n{i} = {i * 7}"))} }}\nexport fn f(p: ptr) -> u32 {{\n  match load(E, p) {{\n{string.Concat(names.Select(i => $"n{i} {{ return {i} }}\n"))}else {{ return 99999 }}\n}}\n}}\n");
        using var native = Native.Load(c.Modules["M"].Pir!, ["f"]);
        using var word = new Room(new byte[8]);
        foreach (var (n, want) in new[] { (0u, 0L), (7u, 1L), (8u, 99999L), (7u * (most - 1), most - 1L), (uint.MaxValue, 99999L) }) {
            BinaryPrimitives.WriteUInt32LittleEndian(word.Span, n);
            Assert.Equal(want, native.Call("f", (long)word), $"the arm of {n}");
        }
    }

    /// <summary>An enum is the checker's: the code is what the same numbers written bare give.</summary>
    [Law("enums/cost-nothing")]
    public static void CostNothing() {
        const string body = """
            state { held: KIND = ONE n: u32 = 0 }
            fn step(s: KIND) -> KIND { return if s == ONE then TWO else ONE }
            export fn run(m: &State) {
              m.held = step(m.held)
              if m.held != TWO { m.n = 5 }
            }
            """;
        string Pir(string module) => Printer.Print(Good(module).Modules["M"].Pir!);
        Assert.Equal(Pir("module M\n" + body.Replace("KIND", "u32", StringComparison.Ordinal).Replace("ONE", "1", StringComparison.Ordinal).Replace("TWO", "2", StringComparison.Ordinal)),
            Pir("module M\nenum Kind: u32 { one = 1 two = 2 }\n" + body.Replace("KIND", "Kind", StringComparison.Ordinal).Replace("ONE", "Kind.one", StringComparison.Ordinal).Replace("TWO", "Kind.two", StringComparison.Ordinal)), "the PIR");
    }

    /// <summary>Names joined from sets of bits: one kind at a time, and nothing but bits is done to them.</summary>
    [Law("enums/sets")]
    public static void Sets() {
        var c = Good("""
            module Uses
            export set Usage: u32 { none = 0 source = 1 target = 2 sampled = 4 both = 3 }
            export set Stage: u64 { copy = 0x100000000 }
            const all: Usage = Usage.source | Usage.target | Usage.sampled
            export fn join(a: Usage, b: Usage) -> Usage { return (a | b) & ~Usage.source ^ Usage.sampled }
            export fn has(a: Usage, b: Usage) -> bool { return a & b == b and a & Usage.target != Usage.none }
            export fn every() -> u32 { return u32(all) }
            export fn stage(p: ptr) -> bool { return load(Stage, p) & Stage.copy != Stage(0) }
            """);
        using var native = Native.Load(c.Modules["Uses"].Pir!, ["join", "has", "every", "stage"]);
        for (var a = 0; a < 16; a++) {
            for (var b = 0; b < 16; b++) {
                Assert.Equal((((a | b) & ~1) ^ 4), (int)native.Call("join", a, b), $"join({a}, {b})");
                Assert.Equal((a & b) == b && (a & 2) != 0 ? 1 : 0, (int)native.Call("has", a, b) & 1, $"has({a}, {b})");
            }
        }
        Assert.Equal(7L, native.Call("every"), "a constant set");
    }

    /// <summary>A shader reads an enum as the number the push block has.</summary>
    [Law("enums/shown")]
    public static void Shown() {
        const string pass = """
            module Face
            input stick: Stick
            enum Mood: u32 { calm = 0 angry = 1 }
            state { mood: Mood = Mood.calm }
            tick {
              match mood {
                calm { if stick.x > 0.5 { mood = Mood.angry } }
                angry { if stick.x < -0.5 { mood = Mood.calm } }
              }
            }
            pass face: graphics(screen, clear = (0, 0, 0, 1)) {
              push { mood2: Mood = shown(mood) }
              vertex(i: vertex_index) -> position { (corner(i), 0, 1) }
              fragment -> color0 {
                match mood2 {
                  calm { (0, 0, 1, 1) }
                  angry { (1, 0, 0, 1) }
                  else { (0, 0, 0, 1) }
                }
              }
              draw 3
            }
            """;
        var face = Good(pass).Modules["Face"];
        Assert.Equal("{mood2: u32}", face.Pass!.Push!.Root.ToString(), "the push block holds its number");
        if (SpirV.SpirvVal.Tool is not null) {
            SpirV.SpirvVal.Check(face.Bytes[face.Pass.Fragment]);
        }
    }

    // ---- a running world's numbers keep their names (spec/layout.md §5, §7)

    static string World(string declaration, string type = "Phase", string value = "Phase.a", string more = "") =>
        $"module Keeper\n{declaration}\nstruct Row {{ x: u32 phase: {type} }}\nstate {{ phase: {type} = {value} row: Row = Row(x = 1, phase = {value}) }}\ntick {{ row.x = row.x }}\n{more}world Zone {{\n  rate 60\n  Keeper()\n  budget {{ cpu 64 KiB, gpu 0 }}\n}}\n";

    const string Base = "enum Phase: u16 { a = 0 b = 1 c = 2 }";

    [LawSource]
    public static IEnumerable<Law> HotUpdate() {
        foreach (var (what, next, code) in new[] {
            ("a name added", "enum Phase: u16 { a = 0 b = 1 c = 2 d = 3 }", ""),
            ("names in another order", "enum Phase: u16 { c = 2 a = 0 b = 1 }", ""),
            ("a wider type", "enum Phase: u32 { a = 0 b = 1 c = 2 }", ""),
            ("a name changed, with its lineage", "enum Phase: u16 { a = 0 bee = 1 from b c = 2 }", ""),
            ("a name changed without it", "enum Phase: u16 { a = 0 bee = 1 c = 2 }", "LAY07"),
            ("a name gone, and retired with its number", "enum Phase: u16 { a = 0 b = 1 retired c = 2 }", ""),
            ("a name gone", "enum Phase: u16 { a = 0 b = 1 }", "LAY07"),
            ("a name retired with another number", "enum Phase: u16 { a = 0 b = 1 retired c = 5 }", "LAY08"),
            ("a name with another number", "enum Phase: u16 { a = 0 b = 2 c = 1 }", "LAY08"),
            ("a narrower type", "enum Phase: u8 { a = 0 b = 1 c = 2 }", "LAY08"),
            ("a set of the same names", "set Phase: u16 { a = 0 b = 1 c = 2 }", "LAY08"),
        }) {
            yield return new Law($"enums/hot-update/{what.Replace(' ', '-').Replace(",", "", StringComparison.Ordinal)}", () => {
                var session = new Session();
                var first = Good(World(Base), session, true).Worlds.Single();
                session.Accept(first);
                var c = session.Compile([new Source("e.puck", World(next))], true);
                Assert.Equal(code, string.Join(' ', c.Diagnostics.Select(d => d.Code).Distinct()), $"{what}:\n{string.Join("\n", c.Diagnostics)}");
                if (code.Length > 0) {
                    Assert.True(c.Diagnostics.All(d => d.Fix.Count > 0), "with a fix");
                    var text = World(next);
                    for (var round = 0; round < 6 && !c.Succeeded; round++) {
                        text = Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics);
                        c = session.Compile([new Source("e.puck", text)], true);
                    }
                    Assert.True(c.Succeeded, $"which composes:\n{string.Join("\n", c.Diagnostics)}\n{text}");
                    return;
                }
                Carried(first, c.Worlds.Single());
            });
        }
        yield return new Law("enums/hot-update/numbers-given-names", () => {
            // A world that kept bare numbers takes an enum over them, and gives it up, without a migrate: a number is its number.
            foreach (var (from, to) in new[] { (World("", "u16", "0"), World(Base)), (World(Base), World("", "u16", "0")), (World("", "u16", "0"), World("enum Phase: u32 { a = 0 b = 1 }")), (World("", "u8", "0"), World(Base)) }) {
                var session = new Session();
                var first = Good(from, session, true).Worlds.Single();
                session.Accept(first);
                Carried(first, Good(to, session, true).Worlds.Single());
            }
        });
    }

    /// <summary>Runs the switch with 1 in one place and 2 in the other, and 77, which has no name, in place of neither.</summary>
    static void Carried(WorldProduct from, WorldProduct to) {
        LayoutDescriptor Layout(Digest d) => to.Layouts.TryGetValue(d, out var l) ? l : from.Layout(d);
        var old = Arena.Genesis(from.Plan, from.Layout, Slice.World);
        var (before, after) = (from.Layout(from.Plan.Blocks[1].Layout), to.Layout(to.Plan.Blocks[1].Layout));
        var (a, b) = ((int)from.Plan.Blocks[1].Offset, (int)to.Plan.Blocks[1].Offset);
        static ulong Read(LayoutDescriptor d, ReadOnlySpan<byte> arena, int block, string path) {
            var (at, type) = d.Locate(path);
            var bytes = new byte[8];
            arena.Slice(block + at, Measure.Of(type, LayoutRule.State).Size).CopyTo(bytes);
            return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        }
        foreach (var (phase, row) in new[] { (1, 2), (77, 1) }) {
            old[a + before.Locate("phase").Offset] = (byte)phase;
            old[a + before.Locate("row/phase").Offset] = (byte)row;
            var next = to.Plan.MigrationFrom(from.Plan.ArenaDigest) is { } program ? Arena.Migrate(program, old, to.Plan, Layout, Slice.World, 1) : old;
            Assert.Equal(((ulong)phase, (ulong)row), (Read(after, next, b, "phase"), Read(after, next, b, "row/phase")), "each number came across as it was");
            Arena.CheckRestore(to.Plan, to.Layout, next);
        }
    }

    [Law("enums/hot-update/renumbered-alias")]
    public static void RenumberedAlias() {
        var session = new Session();
        session.Accept(Good(World(Base), session, true).Worlds.Single());
        var next = World("enum Phase: u16 { a = 0 bee = 7 from b c = 2 }", more: "migrate { phase = old.phase row = old.row }\n");
        var c = session.Compile([new Source("e.puck", next)], true);
        Assert.Equal("T001 T001", string.Join(' ', c.Diagnostics.Select(d => d.Code)), "copying 1 loses its name, in a field and in a struct");
    }

    [Law("enums/hot-update/retired-alias")]
    public static void RetiredAlias() {
        var session = new Session();
        session.Accept(Good(World("enum Phase: u16 { a = 0 bee = 1 from b }"), session, true).Worlds.Single());
        var lost = World("enum Phase: u16 { a = 0 retired bee = 1 }");
        var c = session.Compile([new Source("e.puck", lost)], true);
        Assert.Equal("LAY07", string.Join(' ', c.Diagnostics.Select(d => d.Code)), "retiring bee must also retire b");
        var text = Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics);
        var plan = Good(text, session, true).Worlds.Single();
        var layout = plan.Layout(plan.Plan.Blocks[1].Layout);
        Assert.Equal(layout.Root, LayoutDescriptor.Decode(layout.Encode()).Root, "the retired name's earlier keys survive a restart");
        session.Accept(plan);
        var reuse = lost.Replace("retired", "b = 3 retired", StringComparison.Ordinal);
        Assert.Equal("LAY07", string.Join(' ', session.Compile([new Source("e.puck", reuse)], true).Diagnostics.Select(d => d.Code)), "b stays retired");
        var taken = World("enum Phase: u16 { a = 0 new_value = 1 retired bee = 2 from b }", more: "migrate { phase = old.phase row = old.row }\n");
        Assert.Equal("LAY08", string.Join(' ', session.Compile([new Source("e.puck", taken)], true).Diagnostics.Select(d => d.Code)), "even a migrate cannot give a retired number to a new name");
    }

    /// <summary>Where the numbers do change, a migrate says by name what each becomes: match reads the old names.</summary>
    [Law("enums/migrate")]
    public static void Migrate() {
        var session = new Session();
        session.Accept(Good(World(Base).Replace(" row: Row = Row(x = 1, phase = Phase.a)", "", StringComparison.Ordinal).Replace("row.x = row.x", "", StringComparison.Ordinal), session, true).Worlds.Single());
        var next = World("enum Phase: u16 { a = 0 b = 2 c = 1 }", more: "migrate {\n  match old.phase {\n    a { phase = Phase.a }\n    b { phase = Phase.b }\n    c { phase = Phase.c }\n    else { phase = Phase(u16(old.phase)) }\n  }\n}\n")
            .Replace(" row: Row = Row(x = 1, phase = Phase.a)", "", StringComparison.Ordinal).Replace("row.x = row.x", "", StringComparison.Ordinal);
        var c = Good(next, session, true);
        Assert.True(c.Worlds.Single().Plan.Migrations.Single().Program[^1] is MigrationOp.Call, "the authored migrate runs");
        using var native = Native.Load(c.Modules["Keeper"].Pir!, ["migrate"]);
        using var old = new Room(new byte[8]);
        using var made = new Room(new byte[8]);
        foreach (var (from, to) in new[] { (0, 0), (1, 2), (2, 1), (9, 9) }) {
            BinaryPrimitives.WriteUInt16LittleEndian(old.Span, (ushort)from);
            native.Call("migrate", (long)old, (long)made, 0);
            Assert.Equal((ushort)to, BinaryPrimitives.ReadUInt16LittleEndian(made.Span), $"{from} by its name");
        }
    }

    /// <summary>A number, or a name of another kind, is refused where one kind is needed, and the fix writes the name the number has.</summary>
    [Law("enums/one-kind-at-a-time")]
    public static void OneKind() {
        foreach (var (line, code, fix) in new[] {
            ("p = 1", "T001", "p = Phase.busy"), ("p = 9", "T001", "p = Phase(9)"), ("p = n", "T001", "p = Phase(n)"), ("n = p", "T001", "n = u32(p)"),
            ("if p == 2 { n = 1 }", "T001", "if p == Phase.gone { n = 1 }"), ("if 2 == p { n = 1 }", "T001", "if Phase.gone == p { n = 1 }"), ("if p < Phase.gone { n = 1 }", "T007", "if p == Phase.gone { n = 1 }"),
            ("n = p + 1", "T006", "n = u32(p) + 1"), ("p = Other.x", "T001", null), ("p = Phase.buzy", "N010", "p = Phase.busy"), ("u = u | Phase.busy", "T001", null), ("u = u + Use.a", "T006", "u = u | Use.a"),
            ("u = u | 2", "T001", "u = u | Use.b"), ("p = p | Phase.busy", "T006", null), ("n = t[p & 1]", "T006", null), ("n = t[p]", "T001", null),
        }) {
            var text = $"module M\nenum Phase: u32 {{ idle = 0 busy = 1 gone = 2 }}\nenum Other: u32 {{ x = 0 }}\nset Use: u32 {{ a = 1 b = 2 }}\nconst t: [u32; 2] = (1, 2)\nexport fn f(q: u32) -> u32 {{\n  var p = Phase.idle\n  var u = Use.a\n  var n = q\n  {line}\n  return (n & 1) + (u32(p) & 1) + (u32(u) & 1)\n}}\n";
            var c = FrontLaws.Compile(text);
            Assert.Equal(code, c.Diagnostics.Select(d => d.Code).FirstOrDefault() ?? "nothing", $"'{line}' is refused:\n{string.Join("\n", c.Diagnostics)}");
            if (fix is not null) {
                Assert.True(!c.Diagnostics[0].StandIn && Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics, false) is var mended && mended.Contains($"  {fix}\n", StringComparison.Ordinal), $"'{line}' is mended to '{fix}', not by {c.Diagnostics[0]}");
            }
        }
    }
}
