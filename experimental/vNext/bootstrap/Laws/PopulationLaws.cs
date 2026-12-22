using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// front/populations: a population does what a plain model does. Drawn lists of adding, removing, reading through kept names, changing, and going over
/// all while members are removed and added run in the interpreter and as machine code, at the sizes where words of places end. The state that is left
/// has the one form that saves allow (<c>spec/layout.md</c> §3).
/// </summary>
static class PopulationLaws {
    static readonly int[] Sizes = [1, 2, 63, 64, 65, 130];
    const int Names = 16;

    /// <summary>What each cell has beside its mark in every other program: a row, so that it is made and read in its place.</summary>
    const int Row = 5, RowBegins = 7;

    /// <summary>What the drawn lists are played on: a population of values, one whose members hold a row, and one that lies in the middle of three structs.</summary>
    enum Lie { Plain, Rows, Within }

    static string Program(int size, Lie lie) => lie != Lie.Within ? Program(size, lie == Lie.Rows) : Program(size, false).Replace("cells.Id", "Yard.cells.Id").Replace("own.cells", "own.yards[1].cells")
        .Replace($"  cells: [Cell; ..={size}]", "  yards: [Yard; 3]").Replace("\nfn run(", $$"""

            struct Yard { gold: u16 = 7 last: Yard.cells.Id cells: [Cell; ..={{size}}] }
            fn alone(own: &State) -> bool {
              return own.yards[0].cells.count == 0 and own.yards[2].cells.count == 0 and own.yards[1].gold == 7 and own.yards[2].gold == 7
            }
            fn run(
            """.ReplaceLineEndings("\n")).Replace("  return own.log", "  return if alone(own = &own) then own.log else 0");

    static string Program(int size, bool rows) => $$"""
        module Cells
        struct Cell { mark: u32 next: cells.Id {{(rows ? $"row: [u16; {Row}] = {RowBegins}" : "")}} }
        state {
          cells: [Cell; ..={{size}}]
          kept: [cells.Id; {{Names}}]
          log: u64 = 0
        }
        // Runs a block that adds while the population is gone through.
        fn twice(do: fn(i: u32 in 0..2)) { for i in 0..2 { do(i = i) } }
        fn say(own: &State, what: u32) { own.log = wrap((own.log ^ u64(what)) * 1099511628211) }
        fn one(own: &State, what: u8 in '#'.., which: u8) {
          let k = which & 15
          let step = (what - '#') % 8
          if step < 2 {
            if let id = own.cells.add(Cell(mark = u32(which), next = own.kept[k])) {
              own.kept[k] = id
              say(own = &own, what = id.slot)
              say(own = &own, what = id.generation)
            } else {
              say(own = &own, what = 999)
            }
          }
          if step == 2 { say(own = &own, what = if own.cells.remove(own.kept[k]) then 1 else 0) }
          if step == 3 {
            if let c = own.cells[own.kept[k]] {
              // What takes the whole state may remove who is at hand, so what is said of it is read first.
              let next = c.next
              var row: u32 = 0
              {{(rows ? "for i in 0..length(c.row) { row = wrap(row * 31 + c.row[i]) }" : "")}}
              say(own = &own, what = c.mark)
              say(own = &own, what = row)
              if let d = own.cells[next] { say(own = &own, what = d.mark) }
            } else {
              say(own = &own, what = 77)
            }
          }
          if step == 4 { if let c = &own.cells[own.kept[k]] { c.mark = wrap(c.mark * 3 + 1) {{(rows ? $"c.row[which % {Row}] = which" : "")}} } }
          if step == 7 and which % 8 == 0 { own.cells.clear() }
          if step == 5 {
            var seen: u32 = 0
            for (id, c) in &own.cells {
              seen = wrap(seen * 31 + c.mark + id.slot)
              if c.mark % 3 == which % 3 { own.cells.remove(id) }
            }
            say(own = &own, what = seen)
          }
          if step == 6 {
            var seen: u32 = 0
            for (id, c) in own.cells {
              let mark = c.mark
              seen = wrap(seen * 31 + mark + id.slot)
              if mark & 1 == which & 1 {
                own.cells.remove(id)
                twice(do = (i) { own.cells.add(Cell(mark = mark / 2 + i, next = id)) })
              }
              if mark == 60 { break }
            }
            say(own = &own, what = seen)
          }
          say(own = &own, what = own.cells.count)
        }
        fn run(own: &State, todo: [u8]) -> u64 {
          for i in 0..length(todo) / 2 bound 4096 { one(own = &own, what = max(todo[i * 2], '#'), which = todo[i * 2 + 1]) }
          return own.log
        }
        """;

    /// <summary>What a population is, without any thought of words and bits.</summary>
    sealed class Model(int size, bool rows) {
        readonly (uint Mark, (uint Place, uint Age) Next, ushort[] Row)?[] cells = new (uint, (uint, uint), ushort[])?[size];
        readonly uint[] ages = new uint[size];
        readonly (uint Place, uint Age)[] kept = new (uint, uint)[Names];
        public ulong Log;
        void Say(uint what) => Log = unchecked((Log ^ what) * 1099511628211);
        bool Lives((uint Place, uint Age) id) => id.Place < size && cells[id.Place] is not null && ages[id.Place] == id.Age;
        (uint Place, uint Age)? Add(uint mark, (uint, uint) next) {
            var free = Array.FindIndex(cells, c => c is null);
            if (free < 0) return null;
            cells[free] = (mark, next, [.. Enumerable.Repeat((ushort)RowBegins, rows ? Row : 0)]);
            return ((uint)free, ++ages[free]);
        }
        bool Remove((uint Place, uint Age) id) {
            if (!Lives(id)) return false;
            cells[id.Place] = null;
            return true;
        }

        public void One(byte what, byte which) {
            var k = which & 15;
            var step = (what - '#') % 8;
            switch (step) {
                case 0 or 1:
                    if (Add(which, kept[k]) is { } id) {
                        kept[k] = id;
                        Say(id.Place);
                        Say(id.Age);
                    } else {
                        Say(999);
                    }
                    break;
                case 2: Say(Remove(kept[k]) ? 1u : 0); break;
                case 3:
                    if (Lives(kept[k])) {
                        var c = cells[kept[k].Place]!.Value;
                        Say(c.Mark);
                        Say(c.Row.Aggregate(0u, (sum, n) => unchecked((sum * 31) + n)));
                        if (Lives(c.Next)) Say(cells[c.Next.Place]!.Value.Mark);
                    } else {
                        Say(77);
                    }
                    break;
                case 4:
                    if (Lives(kept[k])) {
                        var old = cells[kept[k].Place]!.Value;
                        cells[kept[k].Place] = (unchecked((old.Mark * 3) + 1), old.Next, old.Row);
                        if (rows) old.Row[which % Row] = which;
                    }
                    break;
                case 7:
                    if (which % 8 == 0) Array.Clear(cells);
                    break;
                default: {
                    var seen = 0u;
                    foreach (var (place, age) in Enumerable.Range(0, size).Where(i => cells[i] is not null).Select(i => ((uint)i, ages[i])).ToList()) {
                        if (!Lives((place, age))) continue;
                        var mark = cells[place]!.Value.Mark;
                        seen = unchecked((seen * 31) + mark + place);
                        if (step == 5) {
                            if (mark % 3 == which % 3) Remove((place, age));
                            continue;
                        }
                        if ((mark & 1) == (which & 1)) {
                            Remove((place, age));
                            Add(mark / 2, (place, age));
                            Add((mark / 2) + 1, (place, age));
                        }
                        if (mark == 60) break;
                    }
                    Say(seen);
                    break;
                }
            }
            Say((uint)cells.Count(c => c is not null));
        }
    }

    internal static Source Standard(string name) =>
        new($"std/{name}.puck", File.ReadAllText(Programs.StandardModules()[name]).ReplaceLineEndings("\n")) { Standard = true };

    /// <summary>Runs drawn lists at one size, and returns the first difference from the model, or null.</summary>
    static string? Differs(int size, Lie lie, int seed, int lists) {
        var rng = new Random(seed);
        var all = Enumerable.Range(0, lists).Select(_ => {
            var todo = new byte[2 * rng.Next(1, 5 + (3 * Math.Min(size, 70)))];
            // Printable, so that the list stands in the program as a text: from `#` to before the backslash.
            for (var i = 0; i < todo.Length; i++) todo[i] = (byte)rng.Next('#', '\\');
            // Most lists fill the population first.
            if (rng.Next(3) > 0) for (var i = 0; i < todo.Length * 2 / 3; i += 2) todo[i] = (byte)'#';
            var model = new Model(size, lie == Lie.Rows);
            for (var i = 0; i < todo.Length; i += 2) model.One(todo[i], todo[i + 1]);
            return (Todo: todo, model.Log);
        }).ToList();
        var text = Program(size, lie) + "\n" + string.Join('\n', all.Select(x => $"example {{\n  let own = stack(State)\n  run(own = &own, todo = \"{string.Concat(x.Todo.Select(b => (char)b))}\") == {x.Log}\n}}")) + "\n";
        var made = new Session().Check([new Source("cells.puck", text), Standard("populations"), Standard("views")]);
        Assert.True(made.All.Count == 0, $"the program at size {size} is refused: {string.Join('\n', made.All.Take(3))}");
        // As machine code, where the interpreter explains a failure.
        if (new Trials().Try(made).FirstOrDefault() is { } wrong) return $"{size} members, as machine code: {wrong}";
        var product = made.Modules["Cells"];
        var linked = made.Linked(Lowering.Lower(product.Symbol!), ["run"]);
        var state = product.Symbol!.State!;
        const int home = 4096;
        foreach (var (todo, log) in all) {
            var memory = new byte[Measure.Round(state.Size, 64) + todo.Length];
            state.Defaults.CopyTo(memory, 0);
            todo.CopyTo(memory, memory.Length - todo.Length);
            var gives = (ulong)new Interpreter(linked, memory) { MemoryBase = home }.Call("run", [home], [home + memory.Length - todo.Length], [todo.Length])[0][0];
            if (gives != log) return $"{size} members, in the interpreter: {gives} is not {log}";
            try {
                Restore.Check(state, memory.AsSpan(0, state.Size));
            } catch (Refusal r) {
                return $"{size} members: the state that is left cannot be saved: {r.Message}";
            }
        }
        return null;
    }

    public static void Hold() => Hold(1);

    public static void Hold(int seed) => Parallel.ForEach(Sizes.SelectMany(size => Enum.GetValues<Lie>().Select(lie => (size, lie))), x => {
        if (Differs(x.size, x.lie, (seed * 100) + x.size, 12) is { } wrong) throw new LawFailure($"{x.lie}: {wrong}");
    });

    // ---- in the node

    const int Few = 66, Many = 130, Leg = 150;

    /// <summary>
    /// A flock that fills in the first half of each leg and loses a part in the second, down to some with the first places. Some sheep like the leader of their time,
    /// who is long gone when the flock has shrunk and grown again.
    /// </summary>
    /// <remarks>The folds have lambs of their own, by the same rule; the edition that has more room has a fold more, and one begins anew now and then.</remarks>
    static string Herd(string flock, int size, string wool, string from) => $$"""
        module Herd
        struct Lamb { mark: u32 {{wool}}likes: Fold.lambs.Id }
        struct Fold { gold: u32 = 3 first: Fold.lambs.Id lambs: [Lamb; ..={{size / 13}}] }
        struct Sheep { mark: u32 {{wool}}likes: {{flock}}.Id? trail: [u16; 6] = 3 }
        state {
          {{flock}}: [Sheep; ..={{size}}]{{from}}
          leader: {{flock}}.Id
          folds: [Fold; {{(wool == "" ? 2 : 3)}}]
          turn: u32 = 0
          likings: u32 = 0
        }
        tick {
          let phase = turn % {{Leg}}
          turn = wrap(turn + 1)
          if phase < {{Leg / 2}} {
            for k in 0..2 { if let id = {{flock}}.add(Sheep(mark = turn, likes = leader)) { leader = id } }
          } else {
            for (id, s) in &{{flock}} {
              if id.slot >= {{Few}} or id.slot % 5 == 0 or s.mark % 4 == 0 {
                {{flock}}.remove(id)
                continue
              }
              s.trail[s.mark % 6] = wrap(u16(wrap(s.mark)))
              s.mark = wrap(s.mark * 5 + 4)
            }
          }
          for i in 0..{{(wool == "" ? 2 : 3)}} {
            if phase < {{Leg / 2}} and turn % 3 != i { if let id = folds[i].lambs.add(Lamb(mark = turn, likes = folds[i].first)) { folds[i].first = id } }
            for (id, l) in &folds[i].lambs {
              if (phase >= {{Leg / 2}} and id.slot >= {{Few / 13}}) or l.mark % 7 == turn % 7 {
                folds[i].lambs.remove(id)
                continue
              }
              l.mark = wrap(l.mark * 3 + 1)
              for k in 0..{{(wool == "" ? 2 : 3)}} { if let loved = folds[k].lambs[l.likes] { likings = wrap(likings * 31 + loved.mark + k) } }
            }
          }
          if turn % 40 == 39 { folds[turn / 40 % {{(wool == "" ? 2 : 3)}}] = Fold(gold = turn) }
          for s in {{flock}} { if let likes = s.likes { if let loved = {{flock}}[likes] { likings = wrap(likings * 31 + loved.mark) } } }
        }
        world slice {
          rate 2520
          Herd()
          budget { cpu 1 MiB, gpu 1 MiB }
        }
        """;

    /// <summary>A world with two rooms of one kind, one of which is taken out and comes back: its population has another number then, and the other room keeps its own.</summary>
    static void ComesBack() {
        const string Pond = "module Pond struct Fish { hp: u32 = 0 } state { fish: [Fish; ..=70] first: fish.Id } begin { first = fish.add(Fish()) else { return } } tick { }\n";
        var session = new Session();
        WorldProduct? before = null;
        byte[] arena = [];
        var layouts = new Dictionary<Digest, LayoutDescriptor>();
        var seen = new List<(ulong? Left, ulong Right)>();
        foreach (var (rooms, k) in new[] { "left: Pond() right: Pond()", "right: Pond()", "left: Pond() right: Pond()" }.Select((r, k) => (r, k))) {
            var made = session.Compile([new Source("ponds.puck", $"{Pond}world ponds {{ rate 60 {rooms} budget {{ cpu 64 KiB, gpu 1 MiB }} }}\n"), Standard("populations"), Standard("views")], true);
            Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics));
            var world = made.Worlds.Single();
            session.Accept(world);
            foreach (var l in world.Layouts) layouts[l.Key] = l.Value;
            arena = k == 0 ? Arena.Genesis(world.Plan, d => layouts[d]) : Arena.Migrate(world.Plan.MigrationFrom(before!.Plan.ArenaDigest)!, arena, world.Plan, d => layouts[d], (ulong)(10 * k));
            before = world;
            ulong? Of(string room) => world.Plan.Blocks.FirstOrDefault(b => b.Key == room) is { } b && layouts[b.Layout].Locate("fish") is (var at, PoolType pool)
                ? BitConverter.ToUInt64(arena, (int)b.Offset + at + Measure.Number(pool, LayoutRule.State)) : null;
            seen.Add((Of("left"), Of("right")!.Value));
        }
        Assert.True(seen[0].Left != seen[0].Right, "two rooms of one kind have one number");
        Assert.True(seen[1].Left is null && seen.All(s => s.Right == seen[0].Right), "a room that stays has another number");
        Assert.True(seen[2].Left is { } back && back != seen[0].Left && back != seen[0].Right, "a room that comes back is taken for the one that went");
    }

    /// <summary>
    /// The node plays a world whose population is renamed and grows while its members gain a part, then shrinks, then grows again. After each tick its state is
    /// the one that the interpreter and the reference migration have.
    /// </summary>
    public static void Moves() {
        ComesBack();
        Played([
            Herd("flock", Few, "", ""), Herd("herd", Many, "wool: u32 in 1..=4 = 2 coat: [u8 in 1..=9; 5] = 4 ", " from flock"), Herd("herd", Few, "wool: u32 in 1..=4 = 2 coat: [u8 in 1..=9; 5] = 4 ", " from flock"),
            Herd("herd", Many, "wool: u32 in 1..=4 = 2 coat: [u8 in 1..=9; 5] = 4 ", " from flock"),
        ], arena => Assert.True(BitOperations.PopCount(arena) is > 0 and < 64, "a flock that moves has both taken and free places"));
        // What structs say of their members, in an array, an optional value, a population and by itself, and what they say after each edit.
        var tight = "low + 5 <= high and all(from <= to) and to.x <= 40";
        Loads(tight);
        Played([Herded("", 40), Herded("low <= high", 40), Herded(tight, 40), Herded(tight, 12), Herded("", 40), Herded("low + near <= high and near + near <= 6", 40), Herded("high - low <= 30 and all(to - from <= 20) and low >= -9", 40)]);
    }

    /// <summary>Spans and boxes of an edition: drawn anew in each tick wherever they satisfy what the edition says, else left as they are.</summary>
    static string Herded(string says, int far) => $$"""
        module Herd
        struct Part {
          near: i8 in -3..=9 = 0
          low: i32 in -{{far}}..={{far}} = 0
          high: i64 in -{{far}}..={{far}} = 9
          from: fixed64x2 in -{{far}}..={{far}} = (0, -1)
          to: fixed64x2 in -{{far}}..={{far}} = (0, 1)
        }{{(says.Length == 0 ? "" : $" where {says}")}}
        struct Sheep { mark: u32 = 0 part: Part = Part() }
        state {
          row: [Part; 5]
          some: Part? = none
          one: Part = Part()
          flock: [Sheep; ..=9]
          turn: u32 = 0
        }
        const near: [i32; 5] = [-1, 0, 4, 5, 31]
        fn drawn(turn: u32, k: u32 in 0..=31, span: i32 in 1..=99) -> i32 in -99..=99 { return i32((wrap(turn * 2654435761 + k * 40503) >> 7) % 199) % span - span / 2 }
        fn part(turn: u32, k: u32 in 0..=15) -> Part? {
          let a = drawn(turn = turn, k = k, span = {{2 * far + 1}})
          // Of the first spans each just satisfies, or just breaks, what an edition says; the others are drawn.
          let b = if k < 5 then a + near[k] else drawn(turn = turn, k = k + 7, span = {{2 * far + 1}})
          let c = drawn(turn = turn, k = k + 13, span = 5)
          let made = Part(near = c, low = clamp(a), high = clamp(b), from = (clamp(a, -{{far}}, {{far}}), clamp(b, -{{far}}, {{far}})), to = (clamp(b, -{{far}}, {{far}}), clamp(a + 1, -{{far}}, {{far}}))) else { return none }
          return made
        }
        tick {
          turn = wrap(turn + 1)
          for k in 0..5 { if let made = part(turn = turn, k = k) { row[k] = made } }
          if let made = part(turn = turn, k = 6) { one = made some = made flock.add(Sheep(mark = turn, part = made)) }
          for (id, s) in &flock { if s.mark % 5 == turn % 5 { flock.remove(id) } }
        }
        world slice {
          rate 2520
          Herd()
          budget { cpu 1 MiB, gpu 1 MiB }
        }
        """;

    /// <summary>The node's own check of a state: 1 if a block of the layout that the text describes can be loaded, else 0, and 10 more if zeros are a value of it. 2 or 3 where the text is no layout.</summary>
    internal static Func<byte[], byte[], uint> Judge() {
        var judge = new Session().Check([new Source("judge.puck", """
            raw module Judge
            import Layouts
            export fn loads(text: [u8], block: [u8], room: &[u8]) -> u32 {
              let v = stack(Layouts.Layout)
              let types = view_from_pointer(&[Layouts.Type], address(room), 64)
              if Layouts.open(v = &v, types = &types, text = text) != .none { return 2 }
              let root = v.types[v.root] else { return 3 }
              return (if Layouts.holds(v = &v, block = block) then 1 else 0) + (if root.zeros then 10 else 0)
            }
            """), .. new[] { "layouts", "views", "integers", "reader", "measures" }.Select(Standard)]);
        Assert.True(judge.All.Count == 0, $"the judge is refused: {string.Join('\n', judge.All.Take(3))}");
        var linked = judge.Linked(Lowering.Lower(judge.Modules["Judge"].Symbol!), ["loads"]);
        return (text, block) => {
            const int home = 4096, room = 4096;
            var (first, whole) = (Measure.Round(text.Length, 8), Measure.Round(block.Length, 8));
            var memory = new byte[first + whole + room];
            text.CopyTo(memory, 0);
            block.CopyTo(memory, first);
            return (uint)new Interpreter(linked, memory) { MemoryBase = home }.Call("loads", [home], [text.Length], [home + first], [block.Length], [home + first + whole], [room])[0][0];
        };
    }

    /// <summary>Whether the compiler loads a block of a layout: 1 or 0, as the node says it.</summary>
    internal static uint Loaded(LayoutDescriptor layout, byte[] block) {
        try {
            Restore.Check(layout, block);
            return 1;
        } catch (Refusal r) when (r.Code == "LAY10") {
            return 0;
        }
    }

    /// <summary>Spoils the numbers of a state whose structs say something, and asks the node and the compiler whether it can be loaded.</summary>
    static void Loads(string says) {
        var (session, judge) = (new Session(), Judge());
        var herd = session.Compile([new Source("herd.puck", Herded(says, 40)), Standard("populations"), Standard("views")], true).Worlds.Single();
        var layout = herd.Layouts.Single(l => l.Key == herd.Plan.Blocks[1].Layout).Value;
        var row = Measure.Struct(layout.Root, LayoutRule.State).Offsets[layout.Root.Fields.ToList().FindIndex(f => f.Key == "row")];
        var part = (StructType)((ArrayType)layout.Root.Fields.Single(f => f.Key == "row").Type).Element;
        var offsets = Measure.Struct(part, LayoutRule.State).Offsets;
        var text = layout.Encode();
        var (rng, seen) = (new Random(5), new int[2]);
        for (var i = 0; i < 400; i++) {
            var block = new byte[Measure.Struct(layout.Root, LayoutRule.State).Size];
            layout.Defaults.CopyTo(block, 0);
            var (at, low) = (row + (rng.Next(5) * Measure.Round(Measure.Struct(part, LayoutRule.State).Size, Measure.Struct(part, LayoutRule.State).Align)), rng.Next(-40, 36));
            BitConverter.TryWriteBytes(block.AsSpan(at + offsets[1]), low);
            BitConverter.TryWriteBytes(block.AsSpan(at + offsets[2]), (long)(low + rng.Next(3, 8)));
            var want = Loaded(layout, block);
            seen[want]++;
            var got = judge(text, block) % 10;
            Assert.True(got == want, $"a span {low} is {(want == 1 ? "loaded" : "refused")} by the compiler, and the node says {got}");
        }
        Assert.True(seen.All(n => n > 50), $"of the states, {seen[0]} are refused and {seen[1]} loaded");

        // Ships that made their crews: the node loads that state, and refuses it once the count of crews says fewer.
        var fleet = session.Compile([new Source("fleets.puck", File.ReadAllText(Path.Combine(Paths.Root, "cases", "fleets.puck")).ReplaceLineEndings("\n")), Standard("populations"), Standard("views")], true);
        var own = fleet.Modules["Fleet"].Symbol!.State!;
        var ships = new byte[Measure.Round(own.Size, 64)];
        own.Defaults.CopyTo(ships, 0);
        for (var i = 0; i < 3; i++) new Interpreter(fleet.Linked(fleet.Modules["Fleet"].Pir!, ["tick"]), ships).Call("tick", [0], [0]);
        ships = ships[..own.Size];
        Assert.True(judge(own.Encode(), ships) == 11, "the node refuses the state of ships with crews of their own");
        ships[Measure.Made((PoolType)own.Locate("ships").Type, LayoutRule.State) + own.Locate("ships").Offset] = 1;
        Assert.True(judge(own.Encode(), ships) == 10, "the node loads ships with more crews than were made");

        // Whether a seat may use a type hangs on its zeros, which are the command of one that gives none.
        seen = new int[2];
        for (var i = 0; i < 400; i++) {
            var type = (StructType)Any(0);
            var zeros = new byte[Measure.Struct(type, LayoutRule.State).Size];
            var one = new LayoutDescriptor(LayoutRule.State, type);
            var want = 11 * Loaded(one, zeros);
            seen[want & 1]++;
            var got = judge(LayoutDescriptor.Decode(one.Encode()).Encode(), zeros);
            Assert.True(got == want, $"zeros are {(want == 11 ? "a" : "no")} value of {type}, and the node says {got}");
        }
        Assert.True(seen.All(n => n > 50), $"of the types, zeros are a value of {seen[1]} and none of {seen[0]}");

        LType Any(int deep) {
            var low = rng.Next(4) == 0 ? 1 : -3;
            switch (deep == 0 ? 0 : rng.Next(deep > 2 ? 3 : 6)) {
                case 1: return new ScalarType(Kind.I32, new Bounds(low, 9));
                case 2: return new VecType(Kind.I16, 2, new Bounds(low, 9));
                case 3: return new ArrayType(Any(deep + 1), 3);
                case 4: {
                    var held = Any(deep + 1);
                    return new EnumType(Kind.U8, false, new EnumValue[] { new("none", 0, Seq<string>.Empty), new("some", 1, Seq<string>.Empty) { Of = held, Start = new byte[Measure.Of(held, LayoutRule.State).Size] } }, Seq<EnumValue>.Empty) { Optional = true };
                }
                case 5: return new EnumType(Kind.U16, false, new EnumValue[] { new("a", Math.Max(low, 0), Seq<string>.Empty), new("b", 7, Seq<string>.Empty) }, Seq<EnumValue>.Empty);
                case 0 when deep > 0: return LType.Of(Kind.U32);
            }
            var bare = new StructType(new Field("low", LType.Of(Kind.I32)), new Field("high", LType.Of(Kind.I64)), new Field("held", Any(deep + 1)), new Field("more", Any(deep + 1)));
            return rng.Next(2) == 0 ? bare : bare with { Facts = new LayoutFact[] { new(new LayoutTerm[] { new(0, Kind.I32, 1), new(8, Kind.I64, -1) }, rng.Next(-1, 2)) } };
        }
    }

    /// <summary>Plays the editions of a world one after the other, in the node and by the interpreter, and compares the state of each tick.</summary>
    internal static void Played(string[] editions, Action<ulong>? moves = null) {
        var session = new Session { Cuts = moves is null };  // As an author's run, which holds and mends where a plan for players is refused.
        using var store = new StoreDirectory();
        var (node, stub) = MappedModules.Headless.Value;
        store.Put(node.Products);
        var legs = editions.Select(text => {
            var c = session.Compile([new Source("herd.puck", text), Standard("populations"), Standard("views")], true);
            Assert.True(c.Succeeded, $"the herd is refused:\n{string.Join('\n', c.Diagnostics)}");
            var world = c.Worlds.Single();
            session.Accept(world);
            store.Put(c.Products);
            store.Put(world.Plan.Encode());
            return (World: world, Tick: c.Linked(c.Modules["Herd"].Pir!, ["tick"]));
        }).ToArray();
        StubLaws.Install(store.Path, stub.Plan, legs[0].World.Plan);
        var tape = store.Save(new Recording(Slice.Of, Enumerable.Range(1, legs.Length * Leg).Select(t => TickInput.Empty((ulong)t)).ToArray()).Encode());
        var id = Slice.World.ToString()[..8];
        var (lines, said) = StubLaws.Played(store.Path, id, [tape.ToString(), .. legs.Skip(1).SelectMany((l, k) => new[] { "--switch", $"{((k + 1) * Leg) + 1}", l.World.Plan.Hash.ToString() })]);

        var layouts = legs.SelectMany(l => l.World.Layouts).DistinctBy(l => l.Key).ToDictionary(l => l.Key, l => l.Value);
        var arena = Arena.Genesis(legs[0].World.Plan, d => layouts[d]);
        for (var t = 1; t <= legs.Length * Leg; t++) {
            var (plan, tick) = (legs[(t - 1) / Leg].World.Plan, legs[(t - 1) / Leg].Tick);
            if (t > 1 && (t - 1) % Leg == 0) {
                var before = legs[((t - 1) / Leg) - 1].World.Plan;
                moves?.Invoke(BitConverter.ToUInt64(arena, (int)before.Blocks[1].Offset));
                arena = Arena.Migrate(plan.MigrationFrom(before.ArenaDigest)!, arena, plan, d => layouts[d], (ulong)t);
            }
            var block = plan.Blocks[1];
            if ((t - 1) % Leg == 0) {
                var numbers = Measure.Pools(layouts[block.Layout].Root, LayoutRule.State).Select(p => BitConverter.ToUInt64(arena, (int)block.Offset + p.At + Measure.Number(p.Pool, LayoutRule.State))).ToList();
                Assert.True(numbers.Distinct().Count() == numbers.Count && !numbers.Contains(0), $"tick {t}: populations share a number: {string.Join(' ', numbers)}");
            }
            var memory = new byte[Measure.Round((int)block.Size, 8) + 40];
            arena.AsSpan((int)block.Offset, (int)block.Size).CopyTo(memory);
            NodeLaws.TickEnv(memory.AsSpan(memory.Length - 40), Slice.World, block.Key, (ulong)t);
            new Interpreter(tick, memory).Call("tick", [0], [memory.Length - 40]);
            memory.AsSpan(0, (int)block.Size).CopyTo(arena.AsSpan((int)block.Offset));
            var want = $"state {StateHash.Compute(Slice.World, (ulong)t, plan.SimPlan, arena)}";
            Assert.True(lines.Count >= t && lines[t - 1].EndsWith(want, StringComparison.Ordinal), $"tick {t}: the node has `{lines.ElementAtOrDefault(t - 1)}` and not `{want}`; it said {said}");
        }
    }
}
