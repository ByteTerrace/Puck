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

    /// <summary>What a loop over a population does when its body, or what it calls, takes members away, brings some, or puts another population in its place.</summary>
    const string Cases = """
        module Cases
        struct Cell { mark: u32 = 0 pos: u32x2 = (1, 1) }
        struct Strip { from: u32 in 0..=9 = 0 to: u32 in 0..=9 = 3 row: [u16; 4] = 1 } where from <= to
        state { cells: [Cell; ..=70] first: cells.Id strips: [Strip; ..=3] kept: Strip boxes: [Box; 2] }
        struct Box { gold: u8 = 3 cells: [Cell; ..=5] }
        fn fill(own: &State, n: u32 in 0..=70) { for k in 0..n { own.cells.add(Cell(mark = k)) } }
        fn cut(own: &State, mark: u32) { for (id, c) in own.cells { if c.mark == mark { own.cells.remove(id) } } }
        fn halve(own: &State) -> u32 {
          var seen: u32 = 0
          for c in own.cells { seen = wrap(seen + 1) cut(own = &own, mark = wrap(c.mark + 1)) }
          return seen
        }
        example {
          let own = stack(State)
          fill(own = &own, n = 10)
          halve(own = &own) == 5
          own.cells.count == 5
        }
        // What is known of the struct around a population stays known when a member comes or goes.
        fn buy(b: &Box) { if b.gold >= 3 { b.cells.add(Cell()) b.gold = b.gold - 3 } }
        fn sell(b: &Box, id: Box.cells.Id) { if b.gold <= 9 { b.cells.remove(id) b.gold = b.gold + 3 } }
        // Each has members of its own, and one that begins anew keeps apart from who was there.
        fn move(from: &Box, to: &Box) { for (id, c) in from.cells { to.cells.add(Cell(mark = c.mark)) from.cells.remove(id) } }
        fn total(of: Box.cells) -> u32 { var n: u32 = 0 for c in of { n = wrap(n + c.mark) } return n }
        example {
          let own = stack(State)
          let id = own.boxes[0].cells.add(Cell(mark = 4)) else { return false }
          own.boxes[0].cells.add(Cell(mark = 5))
          own.boxes[1].cells[id] == none
          move(from = &own.boxes[0], to = &own.boxes[1])
          total(of = own.boxes[0].cells) == 0
          total(of = own.boxes[1].cells) == 9
          own.boxes[1].cells[id] == none
          own.boxes[0] = Box(gold = 1)
          let later = own.boxes[0].cells.add(Cell(mark = 6)) else { return false }
          own.boxes[0].cells[id] == none
          later.slot == id.slot and later.generation == 2
          own.boxes = Box()
          own.boxes[0].cells.count + own.boxes[1].cells.count == 0
          own.boxes[0].gold == 3
        }
        // What a struct says of its members is proved where one is made in its place.
        example {
          let own = stack(State)
          let id = own.strips.add(Strip(from = 4, to = 7)) else { return false }
          own.kept = Strip(to = 9)
          own.kept.row[2] = 5
          let one = own.strips[id] else { return false }
          one.to - one.from == 3
          one.row[3] == 1
          own.strips[id] = own.kept else { return false }
          let two = own.strips[id] else { return false }
          two.to == 9
          two.row[2] == 5
        }
        fn alone(own: &State) { for (i, a) in own.cells { for (id, b) in own.cells { if i != id and a.mark / 2 == b.mark / 2 { own.cells.remove(id) } } } }
        example {
          let own = stack(State)
          fill(own = &own, n = 10)
          alone(own = &own)
          own.cells.count == 5
        }
        fn swapped(own: &State, other: &State) -> u32 {
          var seen: u32 = 0
          for c in own.cells { seen = wrap(seen + 1) own.cells = other.cells }
          return seen
        }
        example {
          let own = stack(State)
          let other = stack(State)
          fill(own = &own, n = 10)
          swapped(own = &own, other = &other) == 1
          own.cells.count == 0
        }
        example {
          let own = stack(State)
          let other = stack(State)
          fill(own = &own, n = 70)
          own.cells.add(Cell()) == none
          own.first == none
          own.first == other.first
          own.cells[own.first] == none
          own.cells.clear()
          own.first = own.cells.add(Cell(mark = 5)) else { return false }
          other = own
          own.cells.clear()
          own.cells[own.first] == none
          other.cells[other.first] != none
          own.first = none
          own.first == none
        }
        fn kill(own: &State, id: cells.Id) -> u32 { own.cells.remove(id) return 3 }
        fn swap(own: &State, id: cells.Id) -> Cell { own.cells.remove(id) own.cells.add(Cell(mark = 50)) return Cell(mark = 9) }
        fn sum(a: u32, b: u32) -> u32 { return wrap(a * 1000 + b) }
        fn written(own: &State, how: u32) -> u32 {
          if how == 0 { own.cells[own.first].mark = kill(own = &own, id = own.first) else { return 1 } }
          if how == 1 { own.cells[own.first].mark += kill(own = &own, id = own.first) else { return 1 } }
          if how == 2 { own.cells[own.first] = swap(own = &own, id = own.first) else { return 1 } }
          if how == 3 { let x = sum(a = own.cells[own.first].mark, b = kill(own = &own, id = own.first)) else { return 1 } return x }
          if how == 4 { let x = sum(a = kill(own = &own, id = own.first), b = own.cells[own.first].mark) else { return 1 } return x }
          if how == 5 { own.cells[own.first].pos.x = kill(own = &own, id = own.first) else { return 1 } }
          return 0
        }
        example {
          for how in 0..6 {
            let own = stack(State)
            own.first = own.cells.add(Cell(mark = 7)) else { return false }
            written(own = &own, how = how) == (if how == 3 then 7003 else 1)
            own.cells.count == (if how == 2 then 1 else 0)
            for c in own.cells { c.mark == 50 }
          }
        }
        fn cull(of: &cells, goes: fn(c: Cell) -> bool) { for (id, c) in of { if goes(c = c) { of.remove(id) } } }
        property(of: &cells, least: u32) {
          cull(of = &of, goes = (c) { c.mark < least })
          for c in of { c.mark >= least }
        }
        fn most(of: cells) -> u32 {
          var best: u32 = 0
          for c in of { best = max(best, c.mark) }
          return best
        }
        example {
          let own = stack(State)
          fill(own = &own, n = 10)
          for c in &own.cells { c.mark = wrap(c.mark + most(of = own.cells)) }
          cull(of = &own.cells, goes = (c) { c.mark % 2 == 0 })
          own.cells.count == 5
          most(of = own.cells) == 45
        }
        """;

    /// <summary>What is refused, each with its code: a line beside a population of cells.</summary>
    static readonly (string Code, string Line)[] Refused = [
        ("E014", "fn f(of: &cells) { for c in &of { of.clear() c.mark = 1 } }"),
        ("E014", "fn g(of: &cells) { of.clear() } fn f(of: &cells) { for c in &of { g(of = &of) c.mark = 1 } }"),
        ("E014", "fn f(own: &State, other: &State) { for c in &own.cells { own.cells = other.cells c.mark = 1 } }"),
        ("E014", "fn kill(own: &State) -> u32 { own.cells.clear() return 3 } fn g(c: &Cell, n: u32) -> u32 { c.mark = n return n } fn f(own: &State) { let x = g(c = &own.cells[own.first], n = kill(own = &own)) else { return } }"),
        ("N011", "fn f(of: cells) { of.clear() }"), ("N011", "fn f(of: cells) { for c in &of { c.mark = 1 } }"), ("N011", "fn g(of: &cells) { of.clear() } fn f(of: cells) { g(of = of) }"),
        ("N011", "tick { first.slot = 3 }"),
        ("T036", "fn each(of: cells, do: fn(id: cells.Id)) { for (id, c) in of { do(id = id) } } fn f(own: &State) { each(of = own.cells, do = (id) { own.cells.remove(id) }) }"),
        ("T048", "fn f(of: &[Cell; ..=70]) { }"), ("T048", "struct Box { one: T cells: [Cell; ..=4] } where T in any fn f(of: &Box(u32)) { of.cells.clear() }"),
        ("T048", "struct Box { cells: [Cell; ..=4] } fn f(to: &Box, from: Box) { to = from }"), ("T048", "struct Box { cells: [Cell; ..=4] } fn f(to: &Box, from: Box) { to.cells = from.cells }"),
        ("T048", "struct Box { cells: [Cell; ..=4] } fn f() { let b = stack(Box) }"), ("T048", "struct Box { cells: [Cell; ..=4] } fn f(to: &Box) { to = Box(cells = 3) }"),
        ("T001", "struct Box { cells: [Cell; ..=70] } fn f(of: &Box) { let id: cells.Id = of.cells.add(Cell()) else { return } }"), ("N011", "struct Box { cells: [Cell; ..=4] } fn f(of: Box) { of.cells.clear() }"),
        ("E014", "struct Box { cells: [Cell; ..=4] } fn f(a: &Box, b: &Box) { for c in &a.cells { b = Box() c.mark = 1 } }"),
        ("E014", "struct Box { cells: [Cell; ..=4] } fn f(all: &[Box; 3], id: Box.cells.Id) { if let c = &all[0].cells[id] { all[1].cells.remove(id) c.mark = 1 } }"),
        ("R001", "struct Box { cells: [Cell; ..=4] } fn f(b: &Box, id: Box.cells.Id) { let c = &b.cells[id] else { return } if c.mark >= 3 { b.cells.add(Cell()) c.mark = c.mark - 3 } }"),
        ("T036", "struct Box { cells: [Cell; ..=4] } fn each(of: &Box, do: fn()) { do() of.cells.clear() } fn f(all: &[Box; 3]) { each(of = &all[0], do = () { all[1].cells.clear() }) }"),
        ("T048", "tick { let c = cells[first] }"),
        ("T011", "tick { cells = [] }"),
        // Scripts of members: a reference ends where its member may go, and is there again after a `wait`.
        ("E014", "script s(c: &Cell) { cells.remove(first) c.mark = 1 }"), ("E014", "script s(id: cells.Id, c: &Cell) { wait 1 if c.mark == 1 { cells.remove(id) } c.mark = 2 }"),
        ("E014", "fn cut(own: &State) { own.cells.clear() } script s(c: &Cell) { cut(own = &state) c.mark = 1 }"),
        ("E014", "script s(c: &Cell) { while true { cells.remove(first) if first == none { wait 1 } c.mark = 1 wait 1 } }"),
        ("N011", "script s(c: &Cell) { c.mark = 1 } tick { for c in cells { c.s() } }"), ("N011", "script s(c: &Cell) { c.mark = 1 } tick { let c = cells[first] else { return } c.s.stop() }"),
        ("E016", "script s(c: &Cell) { c.s() }"), ("E016", "script s(c: &Cell) { wait 1 c.s.stop() }"),
        ("T026", "struct Egg { n: u32 = 0 } script s(id: cells.Id, e: &Egg) { e.n = 1 }"), ("T026", "struct Egg { n: u32 = 0 } script s(e: &Egg) { e.n = 1 }"),
        ("T048", "script s(c: &Cell) { cells[first].mark = 1 }"), ("T048", "script s(c: &Cell) { wait 1 } tick { cells[first].mark = if cells[first].s.running then 1 else 0 }"),
        ("R020", "script s(c: &Cell, a: u32, b: u32) where a < b { c.mark = b - a } tick { cells[first].s(a = 1, b = 1) }"),
        ("R021", "struct Strip { from: u32 in 0..=9 = 0 to: u32 in 0..=9 = 3 row: [u16; 4] } where from <= to fn f(to: &Strip, n: u32 in 0..=9) { to = Strip(from = n) }"),
        ("N011", "struct Strip { row: [u16; 4] } fn f(s: Strip) { s.row[0] = 1 }"), ("N011", "struct Strip { row: [u16; 4] } fn g(s: &Strip) { s.row[0] = 1 } fn f(s: Strip) { g(s = &s) }"),
    ];

    /// <summary>
    /// A save whose ships say that they made fewer crews than the crews they hold say is refused: no number can be given twice. The
    /// fleet of cases/fleets.puck plays three ticks, and its save holds; with the count of its ships set to 1, it is refused.
    /// </summary>
    static void Made() {
        var text = File.ReadAllText(Path.Combine(Paths.Root, "cases", "fleets.puck")).ReplaceLineEndings("\n");
        var made = new Session().Compile([new Source("fleets.puck", text), Standard("populations"), Standard("views")], false);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(3)));
        var product = made.Modules["Fleet"];
        var linked = Bodies.Linked(product.Pir!, ["tick"], n => made.Modules.GetValueOrDefault(n)?.Pir);
        var size = (product.State.Size + 15) / 16 * 16;
        var memory = new byte[size + 48];
        product.State.Defaults.CopyTo(memory, 0);
        for (var t = 1; t <= 3; t++) {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(size), (ulong)t);
            new Interpreter(linked, memory).Call("tick", [[0], [size]]);
        }
        Restore.Check(product.State, memory.AsSpan(0, product.State.Size));
        var (at, type) = product.State.Locate("ships");
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(at + Measure.Made((PoolType)type, LayoutRule.State)), 1);
        try {
            Restore.Check(product.State, memory.AsSpan(0, product.State.Size));
        } catch (Refusal) {
            return;
        }
        throw new LawFailure("front/populations: a save whose ships made one crew and hold three is taken");
    }

    internal static Source Standard(string name, Func<string, string>? edit = null) {
        var text = File.ReadAllText(Path.Combine(Paths.Root, "src", "std", $"{name}.puck")).Replace("\r\n", "\n");
        return new Source($"std/{name}.puck", edit?.Invoke(text) ?? text) { Standard = true };
    }

    /// <summary>Runs drawn lists at one size, and returns the first difference from the model, or null.</summary>
    static string? Differs(int size, Lie lie, int seed, int lists, Func<string, string>? edit = null) {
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
        var made = new Session().Check([new Source("cells.puck", text), Standard("populations", edit), Standard("views")]);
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

    /// <summary>A reference to a member and a block that removes: a use after the call, one in the next run of the block, and one while going through; and a block that only changes and adds.</summary>
    static readonly (string? Code, string Body)[] Blocks = [
        ("E014", "if let s = &flock[leader] { each(count = 2, do = (i) { flock.remove(leader) }) s.mark = 1 }"),
        ("E014", "if let s = &flock[leader] { each(count = 2, do = (i) { s.mark = i flock.remove(leader) }) }"),
        ("E014", "for (id, s) in &flock { each(count = 2, do = (i) { flock.remove(id) }) s.mark = 1 }"),
        ("E014", "if let s = &flock[leader] { both(a = () { s.mark = 1 }, b = () { flock.remove(leader) }) }"),
        ("E014", "if let s = &flock[leader] { both(a = () { flock.remove(leader) }, b = () { s.mark = 1 }) }"),
        ("E014", "if let s = &flock[leader] { asks(a = () { true }, b = () { flock.remove(leader) s.mark = 1 }) }"),
        ("E014", "if let s = &flock[leader] { asks(a = () { s.mark == 1 }, b = () { flock.remove(leader) }) }"),
        (null, "if let s = &flock[leader] { asks(a = () { s.mark == 1 }, b = () { s.mark = 2 }) s.mark = 3 }"),
        (null, "for (id, s) in &flock { each(count = 2, do = (i) { s.mark = wrap(s.mark + i) flock.add(Sheep(mark = i)) }) s.mark = 1 }"),
    ];

    /// <summary>Members that hold arrays, at home in another module: what a tick that has them as an input may do with one while that module's functions may remove it.</summary>
    static readonly (string? Code, string Body)[] Abroad = [
        (null, "for u in force.units { n = wrap(n + Force.power(u = u)) }"),
        (null, "if let u = force.units[last] { n = u.path[2] }"),
        (null, "Force.cull(of = &own, goes = (u) { u.path[1] == n })"),
        (null, "for (id, u) in force.units { let hp = u.hp if force.kill(id = id) { n = hp } }"),
        (null, "let before = force.units.count for b in force.birds { n = wrap(n + 1) force.scare() }"),
        ("E014", "for (id, u) in force.units { if force.kill(id = id) { n = u.hp } }"),
        ("E014", "if let u = force.units[last] { force.scare() n = u.path[2] }"),
        ("N011", "for u in &force.units { u.hp = 1 }"),
        ("N011", "if let u = force.units[last] { u.path[1] = 1 }"),
    ];

    /// <summary>A function with a reference into a variant that runs the block it was given, which writes another variant there.</summary>
    static readonly (string? Code, string Body)[] Given = [
        ("E014", "b() at = s.at"), ("E014", "one(b = b) at = s.at"), ("E014", "one(b = () { b() }) at = s.at"), ("E014", "for i in 0..2 { at = s.at b() }"),
        (null, "at = s.at b()"),
    ];

    public static void Hold() => Hold(1);
    public static void Hold(int seed) {
        Made();
        var cases = new Session().Check([new Source("cases.puck", Cases), Standard("populations"), Standard("views")]);
        Assert.True(cases.All.Count == 0, string.Join('\n', cases.All));
        // One place is passed over: the drawn list that shows it has that place, and the name of who is there.
        const string Skips = "module Skips\nstruct Cell { mark: u32 = 0 }\nstate { cells: [Cell; ..=70] }\nfn cull(of: &cells) { for (id, c) in of { if id.slot != 3 { of.remove(id) } } }\nproperty(of: &cells, id: cells.Id) {\n  cull(of = &of)\n  of[id] == none\n}\n";
        var skips = new Trials().Try(new Session().Check([new Source("skips.puck", Skips), Standard("populations"), Standard("views")])).Select(d => d.ToString()).ToList();
        Assert.True(skips is [var shown] && shown.Contains("`of = [none, none, none, Cell(mark = 0)], id = 3`", StringComparison.Ordinal), $"a place that is passed over shows as {string.Join('\n', skips)}");
        foreach (var (code, line) in Refused) {
            var said = new Session().Check([new Source("refused.puck", line.StartsWith("module", StringComparison.Ordinal) ? line : $"module Refused\nstruct Cell {{ mark: u32 = 0 }}\nstate {{ cells: [Cell; ..=70] first: cells.Id }}\n{line}\n"), Standard("populations"), Standard("views")]).All.Select(d => d.Code).Distinct().ToList();
            Assert.True(said is [var only] && only == code, $"`{line}` is refused with {string.Join(", ", said)} and not {code}");
        }
        Assert.True(new Trials().Try(cases).FirstOrDefault() is not { } first, new Trials().Try(cases).FirstOrDefault()?.ToString() ?? "");
        foreach (var (code, body) in Blocks) {
            var made = new Session().Check([new Source("meadow.puck", $"module Meadow struct Sheep {{ mark: u32 = 0 }} state {{ flock: [Sheep; ..=8] leader: flock.Id }} fn both(a: fn(), b: fn()) {{ b() a() }} fn asks(a: fn() -> bool, b: fn()) {{ if a() {{ b() }} }} fn each(count: u32 in 0..=9, do: fn(i: u32)) {{ for i in 0..count {{ do(i = i) }} }} tick {{ {body} }}"),
                Standard("populations"), Standard("views")]);
            Assert.Equal(code ?? "", string.Join(' ', made.Diagnostics.Select(d => d.Code).Distinct()), body);
        }
        foreach (var (code, body) in Abroad) {
            const string Force = "module Force export struct Unit { hp: u32 = 5 path: [u16; 9] = 2 } struct Bird { hp: u32 = 5 } export state { units: [Unit; ..=20] birds: [Bird; ..=20] } export fn power(u: Unit) -> u32 { return wrap(u.hp + u.path[8]) } export fn kill(own: &State, id: units.Id) -> bool { return own.units.remove(id) } export fn scare(own: &State) { own.birds.clear() } export fn cull(of: &Unit, goes: fn(u: Unit) -> bool) { if goes(u = of) { of.hp = 0 } }\n";
            var made = new Session().Check([new Source("force.puck", Force), new Source("watch.puck", $"module Watch input force: Force state {{ n: u32 = 0 last: Force.units.Id own: Force.Unit }} tick {{ {body} }}\n"), Standard("populations"), Standard("views")]);
            Assert.Equal(code ?? "", string.Join(' ', made.Diagnostics.Select(d => d.Code).Distinct()), body);
        }
        foreach (var (code, body) in Given) {
            var made = new Session().Check([new Source("lent.puck", $"module Lent struct Full {{ at: u32 in 0..=9 = 0 }} enum Met {{ none full(Full) big(u32) }} state {{ more: [Met; 3] = [.none, .none, .none] got: u32 = 0 }} fn one(b: fn()) {{ b() }} fn g(m: &[Met; 3], b: fn()) -> u32 in 0..=9 {{ var at: u32 in 0..=9 = 0 match &m[0] {{ none, big {{ }} full(s) {{ {body} }} }} return at }} tick {{ got = g(m = &more, b = () {{ more[0] = .big(4000000000) }}) }}\n")]);
            Assert.Equal(code ?? "", string.Join(' ', made.Diagnostics.Select(d => d.Code).Distinct()), body);
        }
        Parallel.ForEach(Sizes.SelectMany(size => Enum.GetValues<Lie>().Select(lie => (size, lie))), x => {
            if (Differs(x.size, x.lie, (seed * 100) + x.size, 12) is { } wrong) throw new LawFailure($"{x.lie}: {wrong}");
        });
        // Each fault in how places are kept shows in one of three ways.
        foreach (var (what, was, now) in new[] {
            ("a name is asked for its place alone", "!= 0 and now == of", "!= 0"),
            ("a place is given again under the same name", "generation[place] = before + 1", "generation[place] = max(before, 1)"),
            ("who leaves stays in the bytes", "  Views.clear(of = bytes)\n", ""),
        }) {
            string Planted(string text) => text.Contains(was, StringComparison.Ordinal) ? text.Replace(was, now, StringComparison.Ordinal) : throw new InvalidOperationException($"`{was}` is not in populations.puck");
            Assert.True(Sizes.Any(size => Differs(size, size % 2 == 0 ? Lie.Rows : Lie.Within, (seed * 100) + size, 16, Planted) is not null), $"nobody notices that {what}");
        }
    }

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
        Played([Herded("", 40), Herded("low <= high", 40), Herded(tight, 40), Herded(tight, 12), Herded("", 40), Herded("low + near <= high and near + near <= 6", 40), Herded("high - low <= 30 and all(to - from <= 20) and low >= -9", 40)], null);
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
        Source Own(string folder, string name) => new($"{folder}/{name}.puck", File.ReadAllText(Path.Combine(Paths.Root, "src", folder, $"{name}.puck")).ReplaceLineEndings("\n")) { Standard = folder == "std" };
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
            """), Own("node", "layouts"), Own("node", "programs"), Own("node", "reader"), Own("node", "refusals"),
            .. new[] { "views", "integers", "texts", "sha256", "cpu", "primes" }.Select(n => Own("std", n))]);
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
    internal static void Played(string[] editions, Action<ulong>? moves) {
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
